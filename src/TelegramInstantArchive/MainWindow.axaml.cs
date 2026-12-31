using System.Diagnostics;
using System.IO.Compression;
using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Win32;
#if WINDOWS
using Microsoft.Toolkit.Uwp.Notifications;
#endif
using TelegramInstantArchive.Core;
using System.ComponentModel;

namespace TelegramInstantArchive;

public partial class MainWindow : Window
{
    private readonly ArchiveStore _store;
    private readonly string _dataDirectory;
    private readonly LocalSettings _localSettings;
    private readonly ISecureCredentialStore _secureCredentialStore;
    private readonly TelegramAccountStore _accountStore;
    private readonly TelegramConfigurationProvider _telegramConfiguration;
    private readonly AppLogger _logger;
    private readonly WindowNotificationManager _notifications;
    private readonly ConcurrentDictionary<(long Peer, long Message), int> _downloadProgress = new();
    private ArchiveSettings _settings;
    private readonly DispatcherTimer _refreshTimer = new();
    private string? _renderedPage;
    private string _previewMode = "Dark";
    private string _previewAccent = "Blue";
    private TelegramAccountState _accountState = TelegramAccountState.Empty;
    private TelegramApiCredentials? _apiCredentials;
    private TelegramMonitor? _monitor;
    private string _page = "LoadingConfiguration";
    private string? _loginError;
    private string? _configurationError;
    private decimal? _apiIdValue;
    private string _apiHashInput = string.Empty;
    private bool _showApiHash;
    private string _returnAfterConfiguration = "Login";
    private string _loginPhoneNumber = string.Empty;
    private string? _pendingPhoneNumber;
    private bool _connecting;
    public bool AllowClose { get; set; }

    public MainWindow() : this(((App)Application.Current!).Store, ((App)Application.Current!).DataDirectory) { }

    private MainWindow(ArchiveStore store, string dataDirectory)
    {
        InitializeComponent();
        _store = store;
        _dataDirectory = dataDirectory;
        _localSettings = new LocalSettings(dataDirectory);
        _secureCredentialStore = new LatchkeySecureCredentialStore();
        _accountStore = new TelegramAccountStore(dataDirectory, _secureCredentialStore);
        _telegramConfiguration = new TelegramConfigurationProvider(_secureCredentialStore);
        _logger = new AppLogger(dataDirectory);
        _settings = ArchiveSettings.Default(dataDirectory);
        _refreshTimer.Tick += (_, _) =>
        {
            if (IsVisible && _page is "Dashboard" or "Downloads" or "Storage")
                RenderPage();
        };
        _notifications = new WindowNotificationManager(this)
        {
            Position = NotificationPosition.BottomRight,
            MaxItems = 3
        };
        Opened += OnOpened;
        Closed += OnClosed;
        Closing += OnClosing;
        RenderPage();
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private async void OnOpened(object? sender, EventArgs e)
    {
        try
        {
            _settings = await _localSettings.LoadAsync();
            ApplyAppearanceAndRefresh();
            try
            {
                _accountState = await _accountStore.LoadAsync();
            }
            catch (Exception exception)
            {
                await _logger.WriteAsync("Warning", "Saved Telegram account state could not be loaded.", exception);
                _accountState = TelegramAccountState.Empty;
                ShowNotification("Saved accounts unavailable", "The saved account list could not be read. A new account can be added from Telegram sign-in.");
            }
            if (_settings.BackupDatabase)
            {
                var backupDirectory = Path.Combine(_dataDirectory, "backups");
                var backupPath = Path.Combine(backupDirectory, $"{DateTime.Now:yyyy-MM-dd}.archive.db");
                if (!File.Exists(backupPath))
                    await _store.BackupDatabaseAsync(backupPath);
            }
            try
            {
                _apiCredentials = await _telegramConfiguration.GetCredentialsAsync();
            }
            catch (TelegramCredentialStorageException exception)
            {
                _configurationError = exception.Message;
            }
            if (_apiCredentials is null && _configurationError is null)
            {
                if (_telegramConfiguration.ConfigurationError is not null &&
                    !_telegramConfiguration.ConfigurationError.Contains("not configured", StringComparison.OrdinalIgnoreCase))
                    _configurationError = _telegramConfiguration.ConfigurationError;
            }
            _previewMode = _settings.ThemeMode == "Light" ? "Light" : "Dark";
            _previewAccent = _settings.AccentColor is "Teal" or "Violet" ? _settings.AccentColor : "Blue";
            _page = _settings.AppearanceOnboardingComplete ? InitialPageFor(_apiCredentials) : "AppearanceSetup";
            RenderPage();
            if (_settings.StartWithWindows)
                SetWindowsStartup(true);
            if (_settings.AppearanceOnboardingComplete && _settings.StartMonitoringOnLaunch && _apiCredentials is not null)
                await StartConnectionAsync();
        }
        catch (Exception exception)
        {
            await _logger.WriteAsync("Error", "Application settings could not be loaded.", exception);
            ShowNotification("Startup configuration error", exception.Message);
        }
    }

    private async void OnClosed(object? sender, EventArgs e)
    {
        _refreshTimer.Stop();
        if (_monitor is not null)
            await _monitor.DisposeAsync();
    }

    public async Task ExitAsync()
    {
        if (_monitor is not null)
        {
            await _monitor.DisposeAsync();
            _monitor = null;
        }
        AllowClose = true;
        Close();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (AllowClose)
            return;
        e.Cancel = true;
        Hide();
    }

    private void Navigation_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string page })
        {
            _page = page == "Login" && _apiCredentials is null
                ? "ApiConfiguration"
                : page;
            _loginError = null;
            UpdateNavigationSelection();
            RenderPage();
        }
    }

    internal static string InitialPageFor(TelegramApiCredentials? credentials) =>
        credentials is null ? "ApiConfiguration" : "Login";

    private async void Connection_Click(object? sender, RoutedEventArgs e)
    {
        if (_monitor?.IsConnected == true)
        {
            await _monitor.DisposeAsync();
            _monitor = null;
            SetStatus("Disconnected");
            SetConnectionButton("Connect");
            _page = "Login";
            RenderPage();
            return;
        }

        await StartConnectionAsync();
    }

    private async Task StartConnectionAsync(string? phoneNumber = null, string? selectedAccountId = null)
    {
        if (_connecting)
        {
            ShowNotification("Telegram connection already in progress", "Wait for the current sign-in attempt to finish.");
            return;
        }

        _connecting = true;
        SetConnectionButton("Connecting…");
        try
        {
            try
            {
                _apiCredentials ??= await _telegramConfiguration.GetCredentialsAsync();
            }
            catch (TelegramCredentialStorageException exception)
            {
                _configurationError = exception.Message;
                _page = "ApiConfiguration";
                RenderPage();
                return;
            }

            if (_apiCredentials is null)
            {
                _page = "ApiConfiguration";
                RenderPage();
                SetStatus("API configuration required");
                return;
            }

            if (_monitor is not null)
            {
                await _monitor.DisposeAsync();
                _monitor = null;
            }

            if (selectedAccountId is not null)
                _accountState = await _accountStore.SelectAsync(selectedAccountId);
            else if (!string.IsNullOrWhiteSpace(phoneNumber))
                _accountState = await _accountStore.AddOrSelectAsync(phoneNumber);
            else if (_accountState.SelectedAccountId is null)
                _accountState = await _accountStore.EnsureLegacyAsync();

            var accountId = _accountState.SelectedAccountId
                ?? throw new InvalidOperationException("No Telegram account is selected.");
            if (!string.IsNullOrWhiteSpace(phoneNumber))
                await RememberPhoneNumberAsync(accountId, phoneNumber);
            await ConnectAsync(_apiCredentials.ApiId, _apiCredentials.ApiHash, phoneNumber, accountId);
        }
        finally
        {
            _connecting = false;
            if (_monitor is null)
                SetConnectionButton("Connect");
        }
    }

    private async Task ConnectAccountAsync(string accountId)
    {
        _accountState = await _accountStore.SelectAsync(accountId);
        string? phoneNumber = null;
        try
        {
            phoneNumber = await _accountStore.GetPhoneNumberAsync(accountId);
        }
        catch (Exception exception)
        {
            await _logger.WriteAsync(
                "Warning",
                $"Could not retrieve the saved Telegram phone number ({exception.GetType().Name}).");
        }
        await StartConnectionAsync(phoneNumber, accountId);
    }

    private async Task ConnectAsync(string apiId, string apiHash, string? phoneNumber, string accountId)
    {
        try
        {
            _pendingPhoneNumber = phoneNumber;
            SetStatus("Connecting…");
            SetConnectionButton("Connecting…");
            var sessionDirectory = _accountStore.GetSessionDirectory(accountId);
            _monitor = new TelegramMonitor(_store, _logger, _dataDirectory, _settings, sessionDirectory);
            _monitor.StatusChanged += status => Dispatcher.UIThread.Post(() =>
            {
                SetStatus(status);
                SetConnectionButton(_monitor?.IsConnected == true ? "Disconnect" : "Connect");
            });
            _monitor.Archived += message => Dispatcher.UIThread.Post(() =>
            {
                ShowNotification("Telegram Instant Archive", message);
                if (_page == "Dashboard" || _page == "Downloads")
                    RenderPage();
            });
            _monitor.ProgressChanged += (peer, message, percent) => Dispatcher.UIThread.Post(() =>
            {
                _downloadProgress[(peer, message)] = percent;
                if (_page == "Downloads")
                    RenderPage();
            });
            await Task.Run(() => _monitor.ConnectAsync(apiId, apiHash, PromptAsync));
            var accountName = _monitor.ConnectedAccountName;
            if (!string.IsNullOrWhiteSpace(accountName))
            {
                _accountState = await _accountStore.UpdateDisplayNameAsync(accountId, accountName);
            }
            _page = "Dashboard";
            _loginError = null;
            SetConnectionButton("Disconnect");
            ShowNotification("Telegram connected", "Monitoring conversations you've selected.");
            RenderPage();
        }
        catch (Exception exception)
        {
            if (_monitor is not null)
            {
                await _monitor.DisposeAsync();
                _monitor = null;
            }
            _page = "Login";
            RenderPage();
            var wasCancelled = exception is OperationCanceledException;
            SetStatus(wasCancelled ? "Sign-in cancelled" : "Connection failed");
            SetConnectionButton("Connect");
            if (!wasCancelled)
            {
                await _logger.WriteAsync(
                    "Error",
                    $"Telegram connection failed ({exception.GetType().Name}).");
                _loginError = "Could not connect to Telegram. Check your API credentials and internet connection, then try again.";
                RenderPage();
                ShowNotification("Connection failed", _loginError);
            }
        }
        finally
        {
            _pendingPhoneNumber = null;
        }
    }

    private async Task<string?> PromptAsync(string question)
    {
        if (question.Contains("phone number", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(_pendingPhoneNumber))
        {
            var phoneNumber = _pendingPhoneNumber;
            _pendingPhoneNumber = null;
            return phoneNumber;
        }

        var completion = new TaskCompletionSource<string?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var host = this.FindControl<ContentControl>("PageContent")
                ?? throw new InvalidOperationException("The main page host was not found.");
            host.Content = BuildLoginPromptPage(question, completion);
            SetStatus("Telegram sign-in");
        });
        var response = await completion.Task;
        if (question.Contains("phone number", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(response) &&
            _accountState.SelectedAccountId is { } accountId)
            await RememberPhoneNumberAsync(accountId, response);
        return response;
    }

    private async Task RememberPhoneNumberAsync(string accountId, string phoneNumber)
    {
        try
        {
            await _accountStore.SavePhoneNumberAsync(accountId, phoneNumber);
        }
        catch (Exception exception)
        {
            await _logger.WriteAsync(
                "Warning",
                $"Could not securely remember a Telegram account phone number ({exception.GetType().Name}).");
            Dispatcher.UIThread.Post(() =>
                ShowNotification(
                    "Phone number not remembered",
                    "The account session can still connect, but you may need to enter its phone number again."));
        }
    }

    private void RenderPage()
    {
        var host = this.FindControl<ContentControl>("PageContent")
            ?? throw new InvalidOperationException("The main page host was not found in the window layout.");
        var page = _page switch
        {
            "LoadingConfiguration" => BuildLoadingConfigurationPage(),
            "ApiConfiguration" => BuildApiConfigurationPage(),
            "Login" => BuildLoginPage(),
            "Channels" => BuildConversationsPage(false),
            "Groups" => BuildConversationsPage(true),
            "Archive" => BuildArchivePage(),
            "Downloads" => BuildDownloadsPage(),
            "Storage" => BuildStoragePage(),
            "Settings" => BuildSettingsPage(),
            "AppearanceSetup" => BuildAppearanceSetupPage(),
            _ => BuildDashboardPage()
        };
        var navigating = _renderedPage != _page;
        _renderedPage = _page;
        if (navigating)
            host.Opacity = 0;
        host.Content = page;
        UpdateNavigationSelection();
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(host.Content, page))
                host.Opacity = 1;
        });
    }

    private void ApplyAppearanceAndRefresh()
    {
        ThemePalette.Apply(this, _settings.ThemeMode, _settings.AccentColor);
        _refreshTimer.Stop();
        if (_settings.RefreshIntervalSeconds > 0)
        {
            _refreshTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(_settings.RefreshIntervalSeconds, 15, 300));
            _refreshTimer.Start();
        }
    }

    private static LinearGradientBrush PaletteGradient(string accent)
    {
        var (start, end) = ThemePalette.Gradient(accent);
        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = new GradientStops
            {
                new GradientStop(Color.Parse(start), 0),
                new GradientStop(Color.Parse(end), 1)
            }
        };
    }

    private Control BuildAppearanceSetupPage()
    {
        var content = new StackPanel
        {
            MaxWidth = 660,
            Margin = new Thickness(24),
            Spacing = 16,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var hero = new Border
        {
            Background = PaletteGradient(_previewAccent),
            CornerRadius = new CornerRadius(22),
            Padding = new Thickness(26),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "WELCOME TO TELEGRAM ARCHIVE", FontSize = 10,
                        FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, Opacity = 0.9 },
                    new TextBlock { Text = "Make it yours", FontSize = 34, FontWeight = FontWeight.Bold,
                        Foreground = Brushes.White },
                    new TextBlock { Text = "Choose the look of your workspace before getting started.",
                        FontSize = 14, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White }
                }
            }
        };
        content.Children.Add(hero);
        content.Children.Add(new TextBlock { Text = "Color mode", FontSize = 18, FontWeight = FontWeight.SemiBold });
        var modes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        foreach (var mode in new[] { "Dark", "Light" })
        {
            var button = ActionButton(mode + (_previewMode == mode ? "  ✓" : ""), (_, _) =>
            {
                _previewMode = mode;
                ThemePalette.Apply(this, _previewMode, _previewAccent);
                RenderPage();
            });
            if (_previewMode == mode)
                button.Classes.Add("primary");
            modes.Children.Add(button);
        }
        content.Children.Add(modes);
        content.Children.Add(new TextBlock { Text = "Accent palette", FontSize = 18, FontWeight = FontWeight.SemiBold });
        var palettes = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 10 };
        var index = 0;
        foreach (var accent in new[] { "Blue", "Teal", "Violet" })
        {
            var tile = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10),
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(_previewAccent == accent ? 2 : 1),
                BorderBrush = ThemePalette.Brush(_previewAccent == accent ? "#2C82C3" : "#2A3B4D"),
                Content = new StackPanel
                {
                    Spacing = 7,
                    Children =
                    {
                        new Border { Height = 42, CornerRadius = new CornerRadius(8), Background = PaletteGradient(accent) },
                        new TextBlock { Text = accent + (_previewAccent == accent ? "  ✓" : ""),
                            FontWeight = FontWeight.SemiBold }
                    }
                }
            };
            tile.Click += (_, _) =>
            {
                _previewAccent = accent;
                ThemePalette.Apply(this, _previewMode, _previewAccent);
                RenderPage();
            };
            Grid.SetColumn(tile, index++);
            palettes.Children.Add(tile);
        }
        content.Children.Add(palettes);
        var continueButton = new Button
        {
            Content = "Save appearance and continue",
            Classes = { "action", "primary" },
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        continueButton.Click += async (_, _) =>
        {
            try
            {
                var updated = _settings with
                {
                    ThemeMode = _previewMode,
                    AccentColor = _previewAccent,
                    AppearanceOnboardingComplete = true
                };
                await _localSettings.SaveAsync(updated);
                _settings = updated;
                ApplyAppearanceAndRefresh();
                _page = InitialPageFor(_apiCredentials);
                RenderPage();
            }
            catch (Exception exception)
            {
                ShowNotification("Appearance could not be saved", exception.Message);
            }
        };
        content.Children.Add(continueButton);
        content.Children.Add(new TextBlock
        {
            Text = "You can change these choices anytime in Settings.",
            FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap
        });
        return new ScrollViewer
        {
            Content = content,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
    }

    private Control BuildLoadingConfigurationPage() =>
        new StackPanel
        {
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new ProgressBar { IsIndeterminate = true, Width = 220 },
                new TextBlock { Text = "Loading Telegram configuration…", Opacity = 0.72 }
            }
        };

    private Control BuildApiConfigurationPage()
    {
        var content = new StackPanel
        {
            MaxWidth = 560,
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        content.Children.Add(new Border
        {
            Width = 52,
            Height = 52,
            CornerRadius = new CornerRadius(16),
            Background = ThemePalette.Brush("#2C82C3"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M 12,3 L 21,7 V 12 C 21,17 17,21 12,23 C 7,21 3,17 3,12 V 7 Z M 8,12 L 11,15 L 17,9"),
                Stroke = Brushes.White,
                StrokeThickness = 1.8,
                Width = 27,
                Height = 27,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        });
        content.Children.Add(new TextBlock
        {
            Text = "Configure Telegram API",
            FontSize = 30,
            FontWeight = FontWeight.SemiBold
        });
        content.Children.Add(new TextBlock
        {
            Text = "To connect your Telegram account, Telegram Instant Archive needs your Telegram API credentials. These credentials are provided by Telegram and are stored securely on your device.",
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.76
        });
        content.Children.Add(new TextBlock
        {
            Text = "API ID",
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 6, 0, -8)
        });
        var apiId = new NumericUpDown
        {
            Minimum = 1,
            Maximum = int.MaxValue,
            Increment = 1,
            FormatString = "0",
            Value = _apiIdValue,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 42
        };
        apiId.PropertyChanged += (_, args) =>
        {
            if (args.Property == NumericUpDown.ValueProperty)
                _apiIdValue = apiId.Value;
        };
        content.Children.Add(apiId);
        content.Children.Add(new TextBlock
        {
            Text = "API Hash",
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 6, 0, -8)
        });
        var apiHash = new TextBox
        {
            Text = _apiHashInput,
            PasswordChar = _showApiHash ? '\0' : '•',
            Watermark = "Enter your Telegram API hash",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 42
        };
        apiHash.TextChanged += (_, _) => _apiHashInput = apiHash.Text ?? string.Empty;
        var hashActions = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8
        };
        hashActions.Children.Add(apiHash);
        Button? visibilityButton = null;
        visibilityButton = ActionButton(_showApiHash ? "Hide" : "Show", (_, _) =>
        {
            _showApiHash = !_showApiHash;
            apiHash.PasswordChar = _showApiHash ? '\0' : '•';
            visibilityButton!.Content = _showApiHash ? "Hide" : "Show";
        });
        Grid.SetColumn(visibilityButton, 1);
        hashActions.Children.Add(visibilityButton);
        content.Children.Add(hashActions);
        var developerInfo = new Border
        {
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(10),
            Background = ThemePalette.Brush("#192A38"),
            BorderBrush = ThemePalette.Brush("#294255"),
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = "Don't have API credentials? Sign in to Telegram's official developer portal and create an application.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Opacity = 0.78
            }
        };
        content.Children.Add(developerInfo);
        var portalLink = new TextBlock
        {
            Text = "https://my.telegram.org",
            Foreground = ThemePalette.Brush("#7AB8F5"),
            FontSize = 13,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        portalLink.PointerPressed += (_, _) => OpenTelegramDeveloperPortal();
        content.Children.Add(portalLink);
        if (!string.IsNullOrWhiteSpace(_configurationError))
        {
            content.Children.Add(new Border
            {
                Padding = new Thickness(12),
                CornerRadius = new CornerRadius(8),
                Background = ThemePalette.Brush("#40272B"),
                Child = new TextBlock
                {
                    Text = _configurationError,
                    TextWrapping = TextWrapping.Wrap
                }
            });
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        actions.Children.Add(ActionButton("Save & Continue", async (_, _) =>
        {
            if (apiId.Value is not decimal numericId ||
                numericId != decimal.Truncate(numericId) ||
                numericId <= 0 ||
                numericId > int.MaxValue)
            {
                _configurationError = "Enter a valid positive integer API ID.";
                RenderPage();
                return;
            }

            if (!TelegramApiCredentials.TryCreate(
                    decimal.ToInt32(numericId).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    apiHash.Text,
                    out var credentials))
            {
                _configurationError = "Enter a valid positive integer API ID and a non-empty API hash.";
                RenderPage();
                return;
            }

            try
            {
                await _telegramConfiguration.SaveCredentialsAsync(credentials!);
                var loadedCredentials = await _telegramConfiguration.GetCredentialsAsync();
                if (loadedCredentials != credentials)
                {
                    _configurationError = "Process environment or .env credentials take precedence. Update that configuration source before changing the active API credentials.";
                    RenderPage();
                    return;
                }

                _apiCredentials = loadedCredentials;
                _configurationError = null;
                _loginError = null;
                _apiIdValue = null;
                _apiHashInput = string.Empty;
                _page = "Login";
                SetStatus("Not connected");
                RenderPage();
                ShowNotification("Credentials saved", "Credentials were saved securely. Continue by signing in to Telegram.");
            }
            catch (TelegramCredentialStorageException exception)
            {
                _configurationError = exception.Message;
                RenderPage();
            }
        }));
        actions.Children.Add(ActionButton(
            "Open Telegram Developer Portal",
            (_, _) => OpenTelegramDeveloperPortal()));
        content.Children.Add(actions);
        if (_returnAfterConfiguration == "Settings")
        {
            content.Children.Add(ActionButton("Back to Settings", (_, _) =>
            {
                _page = "Settings";
                _configurationError = null;
                RenderPage();
            }));
        }

        return new ScrollViewer
        {
            Content = new Border
            {
                Background = ThemePalette.Brush("#17222E"),
                BorderBrush = ThemePalette.Brush("#2A3B4D"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(24),
                Margin = new Thickness(24),
                Child = content,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            },
            VerticalContentAlignment = VerticalAlignment.Center
        };
    }

    private void OpenTelegramDeveloperPortal()
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://my.telegram.org") { UseShellExecute = true });
        }
        catch
        {
            _configurationError = "Could not open the Telegram developer portal. Visit https://my.telegram.org in your browser.";
            RenderPage();
        }
    }

    private Control BuildLoginPage()
    {
        var content = new StackPanel
        {
            MaxWidth = 560,
            Spacing = 14,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        content.Children.Add(new Border
        {
            Width = 52,
            Height = 52,
            CornerRadius = new CornerRadius(16),
            Background = ThemePalette.Brush("#2C82C3"),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            Child = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M 3,12 L 22,4 L 17,21 L 11,16 L 8,19 L 8,14 L 18,7 L 6,13 Z"),
                Fill = Brushes.White,
                Width = 27,
                Height = 27,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        });
        content.Children.Add(new TextBlock
        {
            Text = "Sign in to Telegram",
            FontSize = 34,
            FontWeight = FontWeight.SemiBold
        });
        content.Children.Add(new TextBlock
        {
            Text = "Connect your account to start archiving new messages from conversations you choose.",
            FontSize = 15,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.72
        });
        content.Children.Add(new TextBlock
        {
            Text = "Phone number",
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 4, 0, -8)
        });
        var phoneNumber = new TextBox
        {
            Text = _loginPhoneNumber,
            Watermark = "+1 555 123 4567",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 42
        };
        phoneNumber.TextChanged += (_, _) => _loginPhoneNumber = phoneNumber.Text?.Trim() ?? string.Empty;
        content.Children.Add(phoneNumber);

        if (_accountState.Accounts.Count > 0)
        {
            content.Children.Add(new TextBlock
            {
                Text = "Saved accounts",
                FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(0, 8, 0, -6)
            });
            foreach (var account in _accountState.Accounts)
            {
                var row = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
                    ColumnSpacing = 8,
                    Margin = new Thickness(0, 2)
                };
                row.Children.Add(new Border
                {
                    Padding = new Thickness(12, 9),
                    CornerRadius = new CornerRadius(8),
                    Background = ThemePalette.Brush("#192532"),
                    Child = new TextBlock
                    {
                        Text = account.DisplayName,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    }
                });
                var useAccount = ActionButton(
                    _monitor?.IsConnected == true && _accountState.SelectedAccountId == account.Id
                        ? "Connected"
                        : "Connect",
                    async (_, _) => await ConnectAccountAsync(account.Id));
                useAccount.IsEnabled = !(_monitor?.IsConnected == true &&
                                        _accountState.SelectedAccountId == account.Id);
                Grid.SetColumn(useAccount, 1);
                row.Children.Add(useAccount);
                var removeAccount = ActionButton("Remove", async (_, _) =>
                    await RemoveSavedAccountAsync(account.Id));
                removeAccount.IsEnabled = !(_monitor?.IsConnected == true &&
                                            _accountState.SelectedAccountId == account.Id);
                Grid.SetColumn(removeAccount, 2);
                row.Children.Add(removeAccount);
                content.Children.Add(row);
            }
        }

        var steps = new Border
        {
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(10),
            Background = ThemePalette.Brush("#192532"),
            Child = new StackPanel
            {
                Spacing = 5,
                Children =
                {
                    new TextBlock { Text = "What happens next", FontWeight = FontWeight.SemiBold, FontSize = 13 },
                    new TextBlock
                    {
                        Text = "Verify your Telegram login, then choose the conversations you want to archive.",
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Opacity = 0.72
                    }
                }
            }
        };

        if (!string.IsNullOrWhiteSpace(_loginError))
        {
            content.Children.Add(new Border
            {
                Padding = new Thickness(14),
                CornerRadius = new CornerRadius(8),
                Background = ThemePalette.Brush("#40272B"),
                Child = new TextBlock { Text = _loginError, TextWrapping = TextWrapping.Wrap }
            });
        }

        var signIn = ActionButton(
            _accountState.Accounts.Count > 0 ? "Add account and sign in" : "Continue with Telegram",
            async (_, _) =>
            {
                var number = phoneNumber.Text?.Trim();
                if (string.IsNullOrWhiteSpace(number))
                {
                    _loginError = "Enter the phone number connected to your Telegram account.";
                    RenderPage();
                    return;
                }

                _loginPhoneNumber = number;
                await StartConnectionAsync(number);
            });
        signIn.HorizontalAlignment = HorizontalAlignment.Stretch;
        content.Children.Add(signIn);
        content.Children.Add(steps);
        content.Children.Add(new TextBlock
        {
            Text = "Your Telegram login stays on this device. Protected and expiring messages are not archived.",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.58
        });
        return new ScrollViewer
        {
            Content = new Border
            {
                Background = ThemePalette.Brush("#17222E"),
                BorderBrush = ThemePalette.Brush("#2A3B4D"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(30),
                Margin = new Thickness(36),
                Child = content,
                HorizontalAlignment = HorizontalAlignment.Center
            },
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
    }

    private Control BuildLoginPromptPage(string question, TaskCompletionSource<string?> completion)
    {
        var secret = question.Contains("password", StringComparison.OrdinalIgnoreCase);
        var input = new TextBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 42,
            PasswordChar = secret ? '•' : '\0',
            Watermark = secret ? "Enter your Telegram password" : "Enter response"
        };
        var prompt = new StackPanel
        {
            MaxWidth = 560,
            Spacing = 16,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        prompt.Children.Add(new TextBlock { Text = "SECURE SIGN-IN", FontSize = 11, FontWeight = FontWeight.SemiBold, Opacity = 0.6 });
        prompt.Children.Add(new TextBlock
        {
            Text = question.Contains("verification code", StringComparison.OrdinalIgnoreCase)
                ? "Check Telegram"
                : secret ? "Two-step verification" : "Your account details",
            FontSize = 28,
            FontWeight = FontWeight.SemiBold
        });
        prompt.Children.Add(new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap, Opacity = 0.72 });
        prompt.Children.Add(input);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        actions.Children.Add(ActionButton("Continue", (_, _) => completion.TrySetResult(input.Text)));
        actions.Children.Add(ActionButton("Cancel sign-in", (_, _) => completion.TrySetResult(null)));
        prompt.Children.Add(actions);
        return new ScrollViewer
        {
            Content = prompt,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
    }

    private static Control LoginStep(string number, string title, string description) =>
        new Border
        {
            Padding = new Thickness(11, 9),
            CornerRadius = new CornerRadius(9),
            Background = ThemePalette.Brush("#192532"),
            BorderBrush = ThemePalette.Brush("#2A3B4D"),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 13,
                Children =
                {
                    new TextBlock { Text = number, FontWeight = FontWeight.SemiBold, Foreground = ThemePalette.Brush("#7AB8F5") },
                    new StackPanel
                    {
                        Spacing = 3,
                        Children =
                        {
                            new TextBlock { Text = title, FontWeight = FontWeight.SemiBold },
                            new TextBlock { Text = description, FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = 0.62 }
                        }
                    }
                }
            }
        };

    private void UpdateNavigationSelection()
    {
        var navigation = this.FindControl<StackPanel>("NavigationPanel");
        if (navigation is null)
            return;

        foreach (var button in navigation.Children.OfType<Button>().Where(button => button.Classes.Contains("nav")))
        {
            var activePage = _page == "ApiConfiguration" ? "Login" : _page;
            if (Equals(button.Tag, activePage))
                button.Classes.Add("active");
            else
                button.Classes.Remove("active");
        }
    }

    private Control BuildDashboardPage()
    {
        var root = Page("Dashboard", "Your archive at a glance");
        var stats = _store.GetStatisticsAsync().GetAwaiter().GetResult();
        var cards = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*,*"),
            ColumnSpacing = 10,
            Margin = new Thickness(0, 20, 0, 18)
        };
        cards.Children.Add(StatCard("Channels monitored", stats.Channels.ToString()));
        cards.Children.Add(StatCard("Groups monitored", stats.Groups.ToString()));
        cards.Children.Add(StatCard("Messages archived", stats.Messages.ToString("N0")));
        cards.Children.Add(StatCard("Files saved", stats.Files.ToString("N0")));
        for (var index = 0; index < cards.Children.Count; index++)
            Grid.SetColumn(cards.Children[index], index);
        root.Children.Add(cards);
        var status = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(20),
            Margin = new Thickness(0, 2),
            Background = ThemePalette.Brush(_monitor?.IsConnected == true ? "#173B30" : "#202A36"),
            BorderBrush = ThemePalette.Brush(_monitor?.IsConnected == true ? "#2A604C" : "#334252"),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 5,
                Children =
                {
                    new TextBlock { Text = _monitor?.IsConnected == true ? "Monitoring is active" : "Monitoring is stopped", FontSize = 16, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = _monitor?.IsConnected == true ? "New content in enabled conversations will be archived as it arrives." : "Connect your Telegram account and choose conversations to monitor.", Opacity = 0.72 }
                }
            }
        };
        root.Children.Add(status);
        root.Children.Add(SectionTitle("Recent messages"));
        AddMessageRows(root, _store.SearchMessagesAsync(null, null, null, null).GetAwaiter().GetResult().Take(8));
        root.Children.Add(new TextBlock
        {
            Text = $"Archive size  {FormatBytes(stats.Bytes)}",
            Margin = new Thickness(0, 16, 0, 0),
            Opacity = 0.62
        });
        return new ScrollViewer { Content = root };
    }

    private Control BuildConversationsPage(bool groups)
    {
        var kind = groups ? "group" : "channel";
        var root = Page(groups ? "Monitored Groups" : "Monitored Channels",
            groups ? "Groups and supergroups you've joined" : "Channels you've joined");
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 18, 0, 14) };
        toolbar.Children.Add(ActionButton("Add conversation", async (_, _) => await AddConversationsAsync(kind)));
        root.Children.Add(toolbar);
        var conversations = _store.GetConversationsAsync(kind).GetAwaiter().GetResult();
        if (conversations.Count == 0)
        {
            root.Children.Add(EmptyState("No conversations yet", "Connect to Telegram, then add a channel or group."));
            return new ScrollViewer { Content = root };
        }
        foreach (var chat in conversations)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 4) };
            row.Children.Add(new Border
            {
                Padding = new Thickness(15, 12),
                CornerRadius = new CornerRadius(8),
                Background = ThemePalette.Brush("#192532"),
                BorderBrush = ThemePalette.Brush("#2A3B4D"),
                BorderThickness = new Thickness(1),
                Child = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new TextBlock { Text = chat.Title, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = chat.LatestMessage is { Length: > 0 } text ? Truncate(text, 100) : chat.Username is null ? "No archived messages yet" : "@" + chat.Username, FontSize = 12, Opacity = 0.62 }
                    }
                }
            });
            var enabled = new CheckBox { Content = "Monitor", IsChecked = chat.Enabled, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(12, 0) };
            enabled.IsCheckedChanged += async (_, _) =>
            {
                await _store.SetConversationEnabledAsync(chat.PeerId, chat.PeerKind, enabled.IsChecked == true);
                RenderPage();
            };
            Grid.SetColumn(enabled, 1);
            row.Children.Add(enabled);
            var remove = ActionButton("Remove", async (_, _) =>
            {
                await _store.RemoveConversationAsync(chat.PeerId, chat.PeerKind);
                RenderPage();
            });
            Grid.SetColumn(remove, 2);
            row.Children.Add(remove);
            root.Children.Add(row);
        }
        return new ScrollViewer { Content = root };
    }

    private Control BuildArchivePage()
    {
        var root = Page("Message Archive", "Search text and browse your saved conversations");
        var filters = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto"),
            RowSpacing = 8,
            ColumnSpacing = 8,
            Margin = new Thickness(0)
        };
        var search = new TextBox { Watermark = "Search archived message text…" };
        filters.Children.Add(search);
        var kind = new ComboBox { ItemsSource = new[] { "All conversations", "Channels", "Groups" }, SelectedIndex = 0 };
        filters.Children.Add(kind);
        var from = new TextBox { Watermark = "From date (YYYY-MM-DD)" };
        filters.Children.Add(from);
        var to = new TextBox { Watermark = "To date (YYYY-MM-DD)" };
        filters.Children.Add(to);
        var category = new ComboBox
        {
            ItemsSource = new[] { "All types", "Images", "Videos", "Documents", "Audio", "Other" },
            SelectedIndex = 0
        };
        filters.Children.Add(category);
        var sourceOptions = _store.GetConversationsAsync().GetAwaiter().GetResult();
        var attachmentRecords = _store.GetAttachmentsAsync().GetAwaiter().GetResult();
        var source = new ComboBox
        {
            ItemsSource = new[] { "All sources" }.Concat(sourceOptions.Select(item => item.Title)).ToArray(),
            SelectedIndex = 0
        };
        filters.Children.Add(source);
        kind.HorizontalAlignment = HorizontalAlignment.Stretch;
        category.HorizontalAlignment = HorizontalAlignment.Stretch;
        source.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(search, 0);
        Grid.SetColumnSpan(search, 3);
        Grid.SetColumn(kind, 0);
        Grid.SetRow(kind, 1);
        Grid.SetColumn(from, 1);
        Grid.SetRow(from, 1);
        Grid.SetColumn(to, 2);
        Grid.SetRow(to, 1);
        Grid.SetColumn(category, 0);
        Grid.SetRow(category, 2);
        Grid.SetColumn(source, 1);
        Grid.SetRow(source, 2);
        Grid.SetColumnSpan(source, 2);
        root.Children.Add(new Border
        {
            Background = ThemePalette.Brush("#192532"),
            BorderBrush = ThemePalette.Brush("#2A3B4D"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14),
            Margin = new Thickness(0, 18, 0, 12),
            Child = filters
        });
        var results = new StackPanel { Spacing = 4 };
        root.Children.Add(results);

        async Task SearchAsync()
        {
            results.Children.Clear();
            DateTimeOffset? fromDate = DateTimeOffset.TryParse(from.Text, out var fromValue) ? fromValue : null;
            DateTimeOffset? toDate = DateTimeOffset.TryParse(to.Text, out var toValue) ? toValue.AddDays(1).AddTicks(-1) : null;
            var peerKind = kind.SelectedIndex switch { 1 => "channel", 2 => "group", _ => null };
            var fileCategory = category.SelectedIndex switch { 0 => null, > 0 => category.SelectedItem as string, _ => null };
            var sourceName = source.SelectedIndex > 0 && source.SelectedIndex <= sourceOptions.Count
                ? sourceOptions[source.SelectedIndex - 1].Title
                : null;
            var messages = await _store.SearchMessagesAsync(
                search.Text, peerKind, fromDate, toDate, fileCategory, sourceName);
            AddMessageRows(results, messages, showOpenButtons: true, attachments: attachmentRecords);
        }

        search.TextChanged += async (_, _) => await SearchAsync();
        kind.SelectionChanged += async (_, _) => await SearchAsync();
        category.SelectionChanged += async (_, _) => await SearchAsync();
        source.SelectionChanged += async (_, _) => await SearchAsync();
        from.LostFocus += async (_, _) => await SearchAsync();
        to.LostFocus += async (_, _) => await SearchAsync();
        _ = SearchAsync();
        return new ScrollViewer { Content = root };
    }

    private Control BuildDownloadsPage()
    {
        var root = Page("Download Manager", "Media items archived from monitored conversations");
        root.Children.Add(ActionButton("Retry failed downloads", async (_, _) =>
        {
            if (_monitor?.IsConnected != true)
            {
                ShowNotification("Telegram is disconnected", "Connect before retrying downloads.");
                return;
            }
            try
            {
                await _monitor.RetryFailedDownloadsAsync();
                RenderPage();
            }
            catch (Exception exception)
            {
                await _logger.WriteAsync("Error", "Failed downloads could not be retried.", exception);
                ShowNotification("Retry failed", exception.Message);
            }
        }));
        var attachments = _store.GetAttachmentsAsync().GetAwaiter().GetResult();
        if (attachments.Count == 0)
        {
            root.Children.Add(EmptyState("Nothing downloaded yet", "Completed and failed media downloads will appear here."));
            return new ScrollViewer { Content = root };
        }
        foreach (var item in attachments)
        {
            var hasProgress = _downloadProgress.TryGetValue((item.PeerId, item.MessageId), out var percent);
            Control progress = item.State == "downloading"
                ? new ProgressBar
                {
                    Minimum = 0,
                    Maximum = 100,
                    Value = percent,
                    IsIndeterminate = !hasProgress,
                    Height = 6,
                    Margin = new Thickness(0, 5, 0, 0)
                }
                : new TextBlock();
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 4) };
            row.Children.Add(new Border
            {
                Padding = new Thickness(14, 11),
                CornerRadius = new CornerRadius(8),
                Background = ThemePalette.Brush("#192532"),
                BorderBrush = ThemePalette.Brush("#2A3B4D"),
                BorderThickness = new Thickness(1),
                Child = new StackPanel
                {
                    Spacing = 3,
                    Children =
                    {
                        new TextBlock { Text = item.FileName, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = $"{item.SourceName}  ·  {item.Category}  ·  {item.State}{(item.Size.HasValue ? "  ·  " + FormatBytes(item.Size.Value) : "")}", FontSize = 12, Opacity = 0.62 },
                        item.State == "failed" ? new TextBlock { Text = item.Error ?? "Download failed", FontSize = 11, Foreground = Brushes.OrangeRed } : new TextBlock(),
                        progress
                    }
                }
            });
            var open = ActionButton("Open", (_, _) => OpenFile(item.LocalPath));
            open.IsEnabled = item.State == "completed" && item.LocalPath is not null;
            Grid.SetColumn(open, 1);
            row.Children.Add(open);
            root.Children.Add(row);
        }
        return new ScrollViewer { Content = root };
    }

    private Control BuildStoragePage()
    {
        var root = Page("Storage Statistics", "Usage and local archive maintenance");
        var stats = _store.GetStatisticsAsync().GetAwaiter().GetResult();
        root.Children.Add(StatCard("Stored files", stats.Files.ToString("N0")));
        root.Children.Add(StatCard("Disk usage", FormatBytes(stats.Bytes)));
        root.Children.Add(new TextBlock { Text = _settings.ArchiveRoot, Margin = new Thickness(0, 16, 0, 12), TextWrapping = TextWrapping.Wrap });
        root.Children.Add(ActionButton("Delete archived content", async (_, _) =>
        {
            var confirm = await new TextPromptWindow("Type DELETE to remove archived messages and files:", false, "DELETE").ShowDialog<string?>(this);
            if (confirm != "DELETE")
                return;
            try
            {
                var paths = await _store.GetArchiveFilePathsAsync();
                var messages = await _store.SearchMessagesAsync(null, null, null, null, limit: -1);
                var rootPath = Path.GetFullPath(ArchiveFileLayout.Root).TrimEnd(Path.DirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                foreach (var path in paths.Concat(messages.Select(message =>
                             ArchiveFileLayout.MessageTextPath(rootPath, message))).Distinct(StringComparer.OrdinalIgnoreCase))
                    if (Path.GetFullPath(path).StartsWith(rootPath, StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                        File.Delete(path);
                await _store.ClearArchivedContentAsync();
                RenderPage();
                ShowNotification("Archive cleared", "Archived messages and files were deleted.");
            }
            catch (Exception exception)
            {
                await _logger.WriteAsync("Error", "Archived content could not be fully deleted.", exception);
                ShowNotification("Delete failed", exception.Message);
            }
        }));
        return root;
    }

    private Control BuildSettingsPage()
    {
        var root = Page("Settings", "Archive location, downloads, and privacy preferences");
        root.Children.Add(SectionTitle("Appearance"));
        var theme = new ComboBox
        {
            ItemsSource = new[] { "Dark", "Light" },
            SelectedItem = _settings.ThemeMode == "Light" ? "Light" : "Dark",
            MinWidth = 140
        };
        var accent = new ComboBox
        {
            ItemsSource = new[] { "Blue", "Teal", "Violet" },
            SelectedItem = _settings.AccentColor is "Teal" or "Violet" ? _settings.AccentColor : "Blue",
            MinWidth = 140
        };
        var appearance = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        appearance.Children.Add(Labelled("Color mode", theme));
        appearance.Children.Add(Labelled("Accent palette", accent));
        root.Children.Add(appearance);
        root.Children.Add(SectionTitle("Automatic refresh"));
        var refresh = new NumericUpDown
        {
            Minimum = 0, Maximum = 300, Increment = 15,
            Value = _settings.RefreshIntervalSeconds, Width = 140
        };
        root.Children.Add(Labelled("Refresh interval in seconds (0 = off)", refresh));
        root.Children.Add(new TextBlock
        {
            Text = "Refreshes dashboard, download and storage views while the window is visible.",
            FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap
        });
        root.Children.Add(new TextBlock
        {
            Text = "Telegram API Configuration",
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 12, 0, 4)
        });
        root.Children.Add(new Border
        {
            Padding = new Thickness(16),
            CornerRadius = new CornerRadius(12),
            Margin = new Thickness(0, 8, 0, 4),
            Background = ThemePalette.Brush("#192532"),
            BorderBrush = ThemePalette.Brush("#2A3B4D"),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 5,
                Children =
                {
                    new TextBlock
                    {
                        Text = GetTelegramConfigurationStatus(),
                        TextWrapping = TextWrapping.Wrap,
                        Opacity = 0.82
                    },
                    new TextBlock
                    {
                        Text = "API credentials are kept in the operating-system credential store when configured by the app.",
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 12,
                        Opacity = 0.58
                    }
                }
            }
        });
        var credentialActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(0, 10, 0, 16)
        };
        credentialActions.Children.Add(ActionButton(
            "Change API credentials",
            async (_, _) => await OpenApiConfigurationAsync()));
        credentialActions.Children.Add(ActionButton(
            "Remove saved API credentials",
            async (_, _) => await RemoveSavedApiCredentialsAsync()));
        root.Children.Add(credentialActions);
        root.Children.Add(new TextBlock
        {
            Text = "When changing credentials, Telegram session files are retained. Telegram may ask you to authenticate again if the new API credentials are not compatible with an existing session.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.72,
            Margin = new Thickness(0, 12, 0, 16)
        });
        var archiveRoot = new TextBox { Text = ArchiveFileLayout.Root, Width = 580, IsReadOnly = true };
        root.Children.Add(Labelled("Archive location", archiveRoot));
        var concurrent = new NumericUpDown { Minimum = 1, Maximum = 10, Value = _settings.MaxConcurrentDownloads, Width = 120 };
        root.Children.Add(Labelled("Maximum concurrent downloads", concurrent));
        var storageLimit = new NumericUpDown
        {
            Minimum = 0, Maximum = 1_000_000, Increment = 1,
            Value = (decimal)_settings.StorageLimitBytes / (1024m * 1024m * 1024m), Width = 140
        };
        root.Children.Add(Labelled("Storage limit in GB (0 = unlimited)", storageLimit));
        var notifications = new CheckBox { Content = "Show archive notifications", IsChecked = _settings.NotificationsEnabled };
        var autoMonitor = new CheckBox { Content = "Start monitoring when the app launches", IsChecked = _settings.StartMonitoringOnLaunch };
        var startup = new CheckBox { Content = "Start app when I sign in to Windows", IsChecked = _settings.StartWithWindows };
        startup.IsEnabled = OperatingSystem.IsWindows();
        var archiveImages = new CheckBox { Content = "Images", IsChecked = _settings.ArchiveImages };
        var archiveVideos = new CheckBox { Content = "Videos", IsChecked = _settings.ArchiveVideos };
        var archiveDocuments = new CheckBox { Content = "Documents and archives", IsChecked = _settings.ArchiveDocuments };
        var archiveAudio = new CheckBox { Content = "Audio and voice messages", IsChecked = _settings.ArchiveAudio };
        var archiveOther = new CheckBox { Content = "Other attachments", IsChecked = _settings.ArchiveOther };
        var backup = new CheckBox { Content = "Create a daily local database backup", IsChecked = _settings.BackupDatabase };
        root.Children.Add(notifications);
        root.Children.Add(autoMonitor);
        root.Children.Add(startup);
        root.Children.Add(new TextBlock { Text = "Attachment types to archive", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
        root.Children.Add(archiveImages);
        root.Children.Add(archiveVideos);
        root.Children.Add(archiveDocuments);
        root.Children.Add(archiveAudio);
        root.Children.Add(archiveOther);
        root.Children.Add(backup);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 16, 0, 0) };
        actions.Children.Add(ActionButton("Save settings", async (_, _) =>
        {
            try
            {
                _settings = _settings with
                {
                    ArchiveRoot = ArchiveFileLayout.Root,
                    ThemeMode = theme.SelectedItem as string ?? "Dark",
                    AccentColor = accent.SelectedItem as string ?? "Blue",
                    RefreshIntervalSeconds = (int)(refresh.Value ?? 30),
                    MaxConcurrentDownloads = (int)(concurrent.Value ?? 3),
                    StorageLimitBytes = (long)((storageLimit.Value ?? 0) * 1024 * 1024 * 1024),
                    NotificationsEnabled = notifications.IsChecked == true,
                    StartMonitoringOnLaunch = autoMonitor.IsChecked == true,
                    StartWithWindows = startup.IsChecked == true,
                    ArchiveImages = archiveImages.IsChecked == true,
                    ArchiveVideos = archiveVideos.IsChecked == true,
                    ArchiveDocuments = archiveDocuments.IsChecked == true,
                    ArchiveAudio = archiveAudio.IsChecked == true,
                    ArchiveOther = archiveOther.IsChecked == true,
                    BackupDatabase = backup.IsChecked == true
                };
                Directory.CreateDirectory(_settings.ArchiveRoot);
                await _localSettings.SaveAsync(_settings);
                ApplyAppearanceAndRefresh();
                RenderPage();
                SetWindowsStartup(_settings.StartWithWindows);
                if (_monitor is not null)
                    await _monitor.UpdateSettingsAsync(_settings);
                ShowNotification("Settings saved", "Changes are saved on this device.");
            }
            catch (Exception exception)
            {
                await _logger.WriteAsync("Error", "Settings could not be saved.", exception);
                ShowNotification("Settings save failed", exception.Message);
            }
        }));
        actions.Children.Add(ActionButton("Export archive", async (_, _) => await ExportArchiveAsync()));
        root.Children.Add(actions);
        return new ScrollViewer { Content = root };
    }

    private string GetTelegramConfigurationStatus() =>
        _apiCredentials is null
            ? "Not configured. Telegram sign-in is unavailable until API credentials are added."
            : _telegramConfiguration.CredentialSource switch
            {
                TelegramCredentialSource.ProcessEnvironment => "Configured through process environment variables.",
                TelegramCredentialSource.DotEnv => "Configured through the existing .env file.",
                TelegramCredentialSource.EnvironmentAndDotEnv => "Configured using process environment variables and .env values.",
                TelegramCredentialSource.SecureStore => "Configured securely in this device's operating-system credential store.",
                _ => "Telegram API credentials are available."
            };

    private async Task OpenApiConfigurationAsync()
    {
        if (_apiCredentials is not null &&
            _telegramConfiguration.CredentialSource is TelegramCredentialSource.ProcessEnvironment
                or TelegramCredentialSource.DotEnv
                or TelegramCredentialSource.EnvironmentAndDotEnv)
        {
            ShowNotification(
                "Credentials managed externally",
                "Process environment and .env credentials take precedence. Update that source to change the active API credentials.");
            return;
        }

        try
        {
            await DisposeMonitorForConfigurationChangeAsync();
            _apiHashInput = string.Empty;
            _configurationError = null;
            _returnAfterConfiguration = "Settings";
            _page = "ApiConfiguration";
            RenderPage();
        }
        catch (Exception exception)
        {
            await _logger.WriteAsync(
                "Error",
                $"Telegram monitor could not be stopped for credential changes ({exception.GetType().Name}).");
            ShowNotification("Credential change unavailable", "Disconnect from Telegram before changing API credentials.");
        }
    }

    private async Task RemoveSavedApiCredentialsAsync()
    {
        if (_telegramConfiguration.CredentialSource is TelegramCredentialSource.ProcessEnvironment
            or TelegramCredentialSource.DotEnv
            or TelegramCredentialSource.EnvironmentAndDotEnv)
        {
            ShowNotification(
                "Credentials managed externally",
                "This credential source cannot be removed from the app. Remove or update the process environment or .env configuration.");
            return;
        }

        try
        {
            await DisposeMonitorForConfigurationChangeAsync();
            await _telegramConfiguration.ClearCredentialsAsync();
            _apiCredentials = await _telegramConfiguration.GetCredentialsAsync();
            _configurationError = null;
            if (_apiCredentials is null)
            {
                _returnAfterConfiguration = "Settings";
                _page = "ApiConfiguration";
            }
            else
            {
                _page = "Settings";
            }
            RenderPage();
            ShowNotification(
                "Saved credentials removed",
                _apiCredentials is null
                    ? "Telegram sign-in now requires API credentials."
                    : "Securely saved credentials were removed; environment configuration remains active.");
        }
        catch (TelegramCredentialStorageException exception)
        {
            ShowNotification("Credential removal failed", exception.Message);
        }
        catch (Exception exception)
        {
            await _logger.WriteAsync(
                "Error",
                $"Telegram credentials could not be removed ({exception.GetType().Name}).");
            ShowNotification("Credential removal failed", "Disconnect from Telegram and try again.");
        }
    }

    private async Task DisposeMonitorForConfigurationChangeAsync()
    {
        if (_monitor is null)
            return;

        await _monitor.DisposeAsync();
        _monitor = null;
        SetStatus("Disconnected");
        SetConnectionButton("Connect");
    }

    private async Task RemoveSavedAccountAsync(string accountId)
    {
        var confirm = await new TextPromptWindow(
            "Type REMOVE to remove this Telegram account and delete its saved session:",
            false,
            "REMOVE").ShowDialog<string?>(this);
        if (confirm != "REMOVE")
            return;

        try
        {
            if (_monitor?.IsConnected == true &&
                _accountState.SelectedAccountId == accountId)
            {
                await _monitor.DisposeAsync();
                _monitor = null;
                SetStatus("Disconnected");
                SetConnectionButton("Connect");
            }
            _accountState = await _accountStore.RemoveAsync(accountId);
            _loginPhoneNumber = string.Empty;
            RenderPage();
            ShowNotification("Telegram account removed", "The saved account session was removed from this device.");
        }
        catch (Exception exception)
        {
            await _logger.WriteAsync("Error", "Saved Telegram account could not be removed.", exception);
            ShowNotification("Account removal failed", "The account could not be removed. Check that it is not currently in use.");
        }
    }

    private async Task AddConversationsAsync(string kind)
    {
        if (_monitor?.IsConnected != true)
        {
            ShowNotification("Telegram is disconnected", "Connect before adding conversations.");
            return;
        }
        try
        {
            var available = (await _monitor.DiscoverConversationsAsync())
                .Where(chat => chat.PeerKind == kind && !chat.IsProtected)
                .ToArray();
            var selected = await new ConversationPickerWindow(available).ShowDialog<IReadOnlyList<TelegramConversation>?>(this);
            if (selected is null)
                return;
            foreach (var chat in selected)
                await _store.SaveConversationAsync(chat);
            RenderPage();
        }
        catch (Exception exception)
        {
            await _logger.WriteAsync("Error", "Unable to list Telegram conversations.", exception);
            ShowNotification("Could not load conversations", exception.Message);
        }
    }

    private async Task ExportArchiveAsync()
    {
        var dialog = new TextPromptWindow("Enter a full path for the ZIP export:", false,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "TelegramArchive.zip"));
        var path = await dialog.ShowDialog<string?>(this);
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            if (File.Exists(path))
                File.Delete(path);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var archiveRoot = Path.GetFullPath(_settings.ArchiveRoot)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (Path.GetFullPath(path).StartsWith(archiveRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Choose an export path outside the archive folder.");
            var metadataPath = Path.Combine(Path.GetTempPath(), $"tia-export-{Guid.NewGuid():N}.db");
            try
            {
                await _store.BackupDatabaseAsync(metadataPath);
                using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
                foreach (var file in Directory.EnumerateFiles(_settings.ArchiveRoot, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(_settings.ArchiveRoot, file);
                    if (relative is "archive.db" or "archive.db-wal" or "archive.db-shm" ||
                        (!relative.Contains(Path.DirectorySeparatorChar) && relative.StartsWith("archive-migration-", StringComparison.Ordinal)))
                        continue;
                    archive.CreateEntryFromFile(file, relative, CompressionLevel.Optimal);
                }
                archive.CreateEntryFromFile(metadataPath, "metadata/archive.db", CompressionLevel.Optimal);
            }
            finally
            {
                if (File.Exists(metadataPath))
                    File.Delete(metadataPath);
            }
            ShowNotification("Export complete", path);
        }
        catch (Exception exception)
        {
            await _logger.WriteAsync("Error", "Archive export failed.", exception);
            ShowNotification("Export failed", exception.Message);
        }
    }

    private void AddMessageRows(
        Panel panel, IEnumerable<ArchivedMessage> messages, bool showOpenButtons = false,
        IReadOnlyList<AttachmentRecord>? attachments = null)
    {
        var any = false;
        foreach (var message in messages)
        {
            any = true;
            var box = new Border
            {
                Padding = new Thickness(14, 11),
                Margin = new Thickness(0, 3),
                CornerRadius = new CornerRadius(8),
                Background = ThemePalette.Brush("#192532"),
                BorderBrush = ThemePalette.Brush("#2A3B4D"),
                BorderThickness = new Thickness(1),
                Child = new StackPanel
                {
                    Spacing = 5,
                    Children =
                    {
                        new TextBlock { Text = $"{message.SourceName}  ·  {message.SentAt.ToLocalTime():g}", FontSize = 11, Opacity = 0.62 },
                        new TextBlock { Text = message.Text.Length == 0 ? "[Attachment]" : message.Text, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = message.AlbumId is null ? "" : "Media album", FontSize = 10, Opacity = 0.45 }
                    }
                }
            };
            if (showOpenButtons)
            {
                var open = ActionButton("Copy text", (_, _) =>
                {
                    if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                        _ = clipboard.SetTextAsync(message.Text);
                });
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                row.Children.Add(box);
                row.Children.Add(open);
                foreach (var attachment in (attachments ?? Array.Empty<AttachmentRecord>())
                             .Where(item => item.PeerId == message.PeerId &&
                                            item.PeerKind == message.PeerKind &&
                                            item.MessageId == message.Id &&
                                            item.State == "completed" &&
                                            item.LocalPath is not null))
                    row.Children.Add(ActionButton(
                        attachment.FileName, (_, _) => OpenFile(attachment.LocalPath)));
                panel.Children.Add(row);
            }
            else
                panel.Children.Add(box);
        }
        if (!any)
            panel.Children.Add(EmptyState("No matching messages", "New messages from monitored conversations will appear here."));
    }

    private static StackPanel Page(string title, string subtitle)
    {
        var root = new StackPanel
        {
            Margin = new Thickness(34, 30, 34, 30),
            Spacing = 11,
            MaxWidth = 1240,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        root.Children.Add(new TextBlock
        {
            Text = "ARCHIVE WORKSPACE",
            FontSize = 9,
            FontWeight = FontWeight.SemiBold,
            Foreground = ThemePalette.Brush("#78BFEA"),
            Margin = new Thickness(0, 0, 0, 3)
        });
        root.Children.Add(new TextBlock { Text = title, FontSize = 31, FontWeight = FontWeight.SemiBold });
        root.Children.Add(new TextBlock
        {
            Text = subtitle,
            Foreground = ThemePalette.Brush("#9EAFBF"),
            FontSize = 14,
            Margin = new Thickness(0, 0, 0, 8)
        });
        return root;
    }

    private static Control StatCard(string title, string value) =>
        new Border
        {
            Margin = new Thickness(0, 0, 0, 10),
            Padding = new Thickness(19, 18),
            CornerRadius = new CornerRadius(15),
            Background = ThemePalette.Brush("#15212D"),
            BorderBrush = ThemePalette.Brush("#293A4B"),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 7,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 11, Foreground = ThemePalette.Brush("#9AABBB") },
                    new TextBlock { Text = value, FontSize = 27, FontWeight = FontWeight.SemiBold, Foreground = ThemePalette.Brush("#F0F6FB") }
                }
            }
        };

    private static Control EmptyState(string title, string description) =>
        new Border
        {
            Padding = new Thickness(24),
            Margin = new Thickness(0, 10),
            CornerRadius = new CornerRadius(14),
            Background = ThemePalette.Brush("#15212D"),
            BorderBrush = ThemePalette.Brush("#293A4B"),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 7,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = description, Foreground = ThemePalette.Brush("#9EAFBF"), TextWrapping = TextWrapping.Wrap }
                }
            }
        };

    private static TextBlock SectionTitle(string text) =>
        new() { Text = text, FontSize = 18, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 18, 0, 5) };

    private static Control Labelled(string label, Control control)
    {
        var stack = new StackPanel { Spacing = 5, Margin = new Thickness(0, 0, 0, 12) };
        stack.Children.Add(new TextBlock { Text = label, FontSize = 12, Opacity = 0.72 });
        stack.Children.Add(control);
        return stack;
    }

    private static Button ActionButton(string text, EventHandler<RoutedEventArgs> action)
    {
        var button = new Button { Content = text, Classes = { "action" } };
        if (text is "Continue with Telegram" or "Continue" or "Save settings" or "Add conversation" or "Save & Continue")
            button.Classes.Add("primary");
        button.Click += action;
        return button;
    }

    private void SetStatus(string status)
    {
        if (this.FindControl<TextBlock>("StatusText") is { } label)
            label.Text = status;
    }

    private void SetConnectionButton(string text)
    {
        if (this.FindControl<Button>("ConnectionButton") is { } button)
            button.Content = text;
    }

    private void ShowNotification(string title, string message)
    {
        if (!_settings.NotificationsEnabled)
            return;
#if WINDOWS
        if (OperatingSystem.IsWindows())
        {
            try
            {
                new ToastContentBuilder().AddText(title).AddText(message).Show();
                return;
            }
            catch (Exception exception)
            {
                _ = _logger.WriteAsync("Warning", "Windows toast notification failed.", exception);
            }
        }
#endif
        _notifications.Show(new Notification(title, message, NotificationType.Information));
    }

    private static void OpenFile(string? path)
    {
        if (path is not null && File.Exists(path))
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024d:0.0} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024d * 1024):0.0} MB",
        _ => $"{bytes / (1024d * 1024 * 1024):0.00} GB"
    };

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..(maxLength - 1)] + "…";

    private async void SetWindowsStartup(bool enabled)
    {
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (enabled)
            {
                var executable = Environment.ProcessPath;
                if (executable is not null)
                    key.SetValue("TelegramInstantArchive", $"\"{executable}\"");
            }
            else
                key.DeleteValue("TelegramInstantArchive", false);
        }
        catch (Exception exception)
        {
            await _logger.WriteAsync("Error", "Could not update Windows startup registration.", exception);
            ShowNotification("Startup setting failed", exception.Message);
        }
    }
}

internal sealed class TextPromptWindow : Window
{
    public TextPromptWindow(string prompt, bool secret, string? initialValue = null)
    {
        Title = "Telegram Instant Archive";
        Width = 500;
        Height = 210;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var input = new TextBox
        {
            Text = initialValue,
            PasswordChar = secret ? '•' : '\0',
            Watermark = secret ? "Enter securely" : null
        };
        var panel = new StackPanel { Margin = new Thickness(22), Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancel", MinWidth = 82 };
        var confirm = new Button { Content = "Continue", MinWidth = 82, IsDefault = true };
        cancel.Click += (_, _) => Close((string?)null);
        confirm.Click += (_, _) => Close(input.Text);
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        panel.Children.Add(buttons);
        Content = panel;
        Opened += (_, _) => input.Focus();
    }
}

internal sealed class ConversationPickerWindow : Window
{
    public ConversationPickerWindow(IReadOnlyList<TelegramConversation> conversations)
    {
        Title = "Add Telegram conversations";
        Width = 560;
        Height = 560;
        MinWidth = 360;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var list = new ListBox { Margin = new Thickness(0, 10) };
        ScrollViewer.SetVerticalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Visible);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        var checks = new List<CheckBox>();
        foreach (var conversation in conversations)
        {
            var check = new CheckBox
            {
                Content = $"{conversation.Title}{(conversation.Username is null ? "" : "  ·  @" + conversation.Username)}",
                Tag = conversation,
                Padding = new Thickness(8, 6)
            };
            checks.Add(check);
            list.Items.Add(check);
        }
        var root = new Grid
        {
            Margin = new Thickness(20),
            RowDefinitions = new RowDefinitions("Auto,*,Auto")
        };
        var header = new StackPanel { Spacing = 8 };
        header.Children.Add(new TextBlock { Text = "Select conversations to monitor", FontSize = 18, FontWeight = FontWeight.SemiBold });
        var search = new TextBox { Watermark = "Search conversations..." };
        search.TextChanged += (_, _) =>
        {
            var query = search.Text?.Trim() ?? string.Empty;
            list.Items.Clear();
            foreach (var check in checks)
            {
                var conversation = (TelegramConversation)check.Tag!;
                if (query.Length == 0 || conversation.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    conversation.Username?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                    list.Items.Add(check);
            }
        };
        header.Children.Add(search);
        root.Children.Add(header);
        Grid.SetRow(list, 1);
        root.Children.Add(list);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancel" };
        var add = new Button { Content = "Add selected", IsDefault = true };
        cancel.Click += (_, _) => Close((IReadOnlyList<TelegramConversation>?)null);
        add.Click += (_, _) =>
        {
            var selected = checks
                .Where(check => check.IsChecked == true)
                .Select(check => (TelegramConversation)check.Tag!)
                .ToArray();
            Close((IReadOnlyList<TelegramConversation>)selected);
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(add);
        Grid.SetRow(buttons, 2);
        root.Children.Add(buttons);
        Content = root;
    }
}
