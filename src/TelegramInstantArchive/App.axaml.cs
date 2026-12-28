using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using TelegramInstantArchive.Core;

namespace TelegramInstantArchive;

public partial class App : Application
{
    private MainWindow? _mainWindow;

    public ArchiveStore Store { get; private set; } = null!;
    public string DataDirectory { get; private set; } = string.Empty;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            DataDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TelegramInstantArchive");
            Directory.CreateDirectory(DataDirectory);
            ArchiveFileLayout.PrepareAsync(DataDirectory).GetAwaiter().GetResult();
            Store = new ArchiveStore(Path.Combine(ArchiveFileLayout.Root, "archive.db"));
            Store.InitializeAsync().GetAwaiter().GetResult();
            _mainWindow = new MainWindow();
            desktop.MainWindow = _mainWindow;

            var menu = new NativeMenu();
            var open = new NativeMenuItem("Open Telegram Instant Archive");
            void ShowArchiveWindow()
            {
                _mainWindow.Show();
                _mainWindow.WindowState = Avalonia.Controls.WindowState.Normal;
                _mainWindow.Activate();
            }
            open.Click += (_, _) => ShowArchiveWindow();
            var exit = new NativeMenuItem("Exit");
            exit.Click += async (_, _) =>
            {
                await _mainWindow.ExitAsync();
                desktop.Shutdown();
            };
            menu.Items.Add(open);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(exit);
            var iconStream = AssetLoader.Open(new Uri("avares://TelegramInstantArchive/Assets/Lock.png"));
            var trayIcon = new TrayIcon
            {
                Icon = new WindowIcon(iconStream),
                ToolTipText = "Telegram Instant Archive",
                Menu = menu
            };
            trayIcon.Clicked += (_, _) => ShowArchiveWindow();
            TrayIcon.SetIcons(this, new TrayIcons { trayIcon });
            desktop.Exit += (_, _) => Store.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
