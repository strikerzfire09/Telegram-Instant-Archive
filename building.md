# Building Telegram Instant Archive

## Prerequisites

- .NET 8 SDK.
- Windows 10/11, macOS, or Linux for the corresponding desktop build.

Telegram API configuration is not required to compile or run tests. For live Telegram sign-in, the app publisher must provision its `TELEGRAM_API_ID` and `TELEGRAM_API_HASH`. End users do not need to register for or enter these values. The login page displays a configuration message when a distribution is not provisioned.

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

## Publish a self-contained application

Publish from the target OS. Output is platform-specific; builds should be signed/notarized before public distribution where required.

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
