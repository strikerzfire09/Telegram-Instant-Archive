<div align="center">

# Telegram Instant Archive

**A native, local-first desktop archive for Telegram conversations you can access.**

![.NET 8](https://img.shields.io/badge/.NET-8-512BD4?logo=dotnet&logoColor=white)
![Avalonia UI](https://img.shields.io/badge/UI-Avalonia-8B5CF6)
![Platforms](https://img.shields.io/badge/Platforms-Windows%20%7C%20macOS%20%7C%20Linux-2E8B57)

</div>

Telegram Instant Archive monitors channels, groups, and supergroups selected by the signed-in user. New message text and supported media are recorded locally as updates arrive.

> **Privacy first:** archived content, the SQLite database, and downloaded files stay on this device. The app skips messages marked protected or expiring instead of trying to preserve them.

## At a glance

| Area | What it does |
|---|---|
| **Telegram** | User-account sign-in, joined conversation discovery, real-time updates |
| **Archive** | Message text, source, Telegram message ID, publication time, and album relationship |
| **Media** | Images, video, audio, documents, PDFs, ZIPs, and other downloadable documents |
| **Desktop** | Avalonia UI, system tray, archive search, download status, Windows toast notifications |
| **Reliability** | SQLite/WAL, duplicate message detection, bounded downloads, retries, interrupted-download recovery |
| **Privacy** | Publisher-provided Telegram app configuration, local files, no archive upload, respects Telegram protection and TTL flags |

## Quick start

### 1. Build and launch

Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), then run from the project root:

```powershell
dotnet restore TelegramInstantArchive.sln
dotnet run --project src\TelegramInstantArchive\TelegramInstantArchive.csproj --framework net8.0-windows10.0.17763.0
```

For macOS/Linux, run the cross-platform target with `--framework net8.0`.

### 2. Connect Telegram

1. Select **Telegram sign-in** and enter your phone number.
2. Complete Telegram's verification-code and (if enabled) two-step-password prompts.
3. Add conversations from **Monitored Channels** or **Monitored Groups**, then enable monitoring.

The app publisher supplies Telegram's app configuration; users do not need to register for or enter API keys. If the sign-in page says the app is not configured, that distribution needs to be configured by its publisher before Telegram sign-in can work.

For a publisher/developer build, copy `.env.example` to `.env` and set `TELEGRAM_API_ID` and `TELEGRAM_API_HASH`. The app reads `.env` from the repository root or next to its executable; process environment variables take precedence. `.env` is ignored by Git and must not be committed.

Closing the window hides the app in the system tray so monitoring can continue. Choose **Exit** from the tray menu to stop it.

## How it is built

```mermaid
flowchart LR
    TG[Telegram MTProto API] --> WC[WTelegramClient]
    WC --> MON[Monitor and archive service]
    MON --> DB[(SQLite)]
    MON --> FS[Local media folders]
    DB --> UI[Avalonia desktop UI]
    FS --> UI
```

- **Avalonia** provides the native desktop shell and cross-platform UI.
- **WTelegramClient** uses Telegram's MTProto client API. It is a third-party library, not maintained by Telegram.
- **SQLite** stores conversations, messages, attachment metadata, and download state. Optional daily database backups are available.
- **Telegram app configuration:** supplied by the app publisher at runtime. Users enter only their Telegram account sign-in details; the Telegram client session is stored locally by WTelegramClient.

## Local data

- **Media archive:** `Documents\TelegramArchive` by default; change it in Settings.
- **App data:** `%LOCALAPPDATA%\TelegramInstantArchive` on Windows; the OS-specific .NET local application-data directory on macOS/Linux.
- **Layout:** `Channels\<name>\Messages\<category>` and `Groups\<name>\Messages\<category>`.
- **Diagnostics:** `diagnostics.log` in the app-data directory. Login codes and passwords are not intentionally logged.

Settings include attachment-category preferences, concurrent download limits, a storage cap, Windows sign-in startup, notifications, daily database backups, and ZIP export (media plus SQLite metadata).

## Build, test, and publish

The full prerequisites and platform-specific commands are in **[building.md](building.md)**.

Run the tests:

```powershell
dotnet test TelegramInstantArchive.sln
```

The refreshed self-contained Windows x64 executable is available at `publish\win-x64-dotenv\TelegramInstantArchive.exe`. The project can also be published for macOS and Linux; each output is specific to its target OS and architecture. An MSI/MSIX installer and code signing are not included.

## Privacy and Telegram compatibility

- Only newly delivered messages from conversations explicitly enabled in the app are archived. Recovery requests only a specific message when a previous download was interrupted; the app does not bulk-fetch old history.
- Messages marked `noforwards` or with a TTL/expiry are skipped. The app does not bypass disappearing-message protections.
- Telegram API configuration is provisioned by the app publisher. Login codes and passwords are sensitive and are used only for Telegram sign-in; do not share them. Telegram may apply additional scrutiny to accounts using unofficial client libraries. Follow Telegram's API terms and applicable privacy laws.
- Interrupted media downloads restart from the beginning when recovery is possible; Telegram does not provide a portable resume token for this workflow.

## Platform notes

- Windows includes the system tray, native toast notifications, and Windows sign-in startup registration.
- macOS/Linux use the cross-platform Avalonia target and in-app notifications. OS-specific autostart packaging is not included.
- macOS releases should be signed and notarized before distribution.
