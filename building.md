# Building Telegram Instant Archive

Use `builder.ps1` on Windows or `builder.sh` on Linux/macOS for the interactive build/install menu. `builder.cmd` is also available for Command Prompt. Each helper offers current-user installation, a portable single-file app, and a self-contained executable folder.

## Prerequisites

- .NET 8 SDK.
- Windows 10/11, macOS, or Linux for the corresponding native build.

Telegram API configuration is not required to compile or publish the app. Users can provide credentials during first launch; developer `.env` configuration is optional.

## Restore, build, and test

Run these commands from the repository root:

```powershell
dotnet restore TelegramInstantArchive.sln
dotnet build TelegramInstantArchive.sln --configuration Release --no-restore
dotnet test TelegramInstantArchive.sln --configuration Release --no-restore
```

The app has two target frameworks: `net8.0` for cross-platform desktop builds and `net8.0-windows10.0.17763.0` for Windows-specific toast notifications.

## Run from source

```powershell
dotnet run --project src\TelegramInstantArchive\TelegramInstantArchive.csproj --framework net8.0
```

To run the Windows-specific target:

```powershell
dotnet run --project src\TelegramInstantArchive\TelegramInstantArchive.csproj --framework net8.0-windows10.0.17763.0
```

## Build a self-contained application

Run the matching helper from the repository root, or pass its path from another working directory. Choose an output mode:

1. **System install** installs for the current user without requiring administrator access. Windows uses `%LOCALAPPDATA%\Programs\TelegramInstantArchive` and adds a Start Menu shortcut. Linux uses `~/.local/opt/TelegramInstantArchive` and adds an applications-menu entry. macOS creates `~/Applications/Telegram Instant Archive.app`. Updates preserve the installed `archived` directory.
2. **Portable executable** publishes a self-contained single-file apphost (`.exe` on Windows).
3. **Binaries and executable folder** publishes a self-contained folder containing the apphost and required dependencies.

The helpers run the test suite first by default and use unique timestamped build folders under `publish/local/`, so the portable and folder modes do not overwrite existing builds or archive data.

**Windows PowerShell:**

```powershell
.\builder.ps1
```

For non-interactive use, pass `-Choice 1`, `-Choice 2`, or `-Choice 3`.

For Command Prompt:

```bat
builder.cmd
```

**Linux or macOS:**

```sh
sh builder.sh
```

For non-interactive use, pass `--mode 1`, `--mode 2`, or `--mode 3`. Add `-SkipTests` to `builder.ps1`, or `--skip-tests` to `builder.sh`, to skip the test run. Portable and folder outputs are placed in `publish/local/<runtime-id>/<timestamp>/`. The Windows apphost ends in `.exe`; Linux and macOS apphosts are named `TelegramInstantArchive`.

The scripts build the host platform and architecture. For cross-publishing or release packaging, use the commands and matrix below. Builds should be signed/notarized before public distribution where required.

### Windows x64

```powershell
dotnet publish src\TelegramInstantArchive\TelegramInstantArchive.csproj `
  --framework net8.0-windows10.0.17763.0 `
  --configuration Release `
  --runtime win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugSymbols=false `
  -p:DebugType=None `
  --output publish\win-x64
```

The apphost is `publish\win-x64\TelegramInstantArchive.exe`.

### macOS

On macOS, publish the architecture you need:

```sh
dotnet publish src/TelegramInstantArchive/TelegramInstantArchive.csproj \
  -f net8.0 -c Release -r osx-arm64 --self-contained true \
  -p:PublishSingleFile=true -o publish/osx-arm64

dotnet publish src/TelegramInstantArchive/TelegramInstantArchive.csproj \
  -f net8.0 -c Release -r osx-x64 --self-contained true \
  -p:PublishSingleFile=true -o publish/osx-x64
```

### Linux x64

```sh
dotnet publish src/TelegramInstantArchive/TelegramInstantArchive.csproj \
  -f net8.0 -c Release -r linux-x64 --self-contained true \
  -p:PublishSingleFile=true -o publish/linux-x64
```

For other Linux architectures, use the matching .NET runtime identifier. The Linux desktop session must provide Avalonia's native windowing dependencies.

## Publisher Telegram configuration

For local development, copy `.env.example` to `.env` and set your Telegram API ID and hash:

```dotenv
TELEGRAM_API_ID=your_api_id
TELEGRAM_API_HASH=your_api_hash
```

The app loads credentials in this order: process environment variables, `.env` from the repository root or next to the executable, then the operating-system credential store. Process environment values take precedence over `.env`. `.env` is ignored by Git and must never be committed. Release builds do not need credentials; users without environment or `.env` values configure them on first launch, where they are saved to Windows Credential Manager, macOS Keychain, or Linux Secret Service. No plain-text fallback is used.

## Troubleshooting

- If restore fails, check NuGet connectivity, then rerun `dotnet restore TelegramInstantArchive.sln`.
- If secure credential storage is unavailable, configure the operating-system credential service (on Linux, a Secret Service-compatible keyring must be running).
- Live sign-in also requires an accessible Telegram account and any requested verification code or two-step password.
- Telegram sessions, settings, and logs are stored under the OS local application-data directory. The archive database and downloaded media are stored in the `archived` directory beside the executable; database backups are under `backups` in the application-data directory.

See [README.md](README.md) for the application architecture, configuration, privacy behavior, and usage instructions.
