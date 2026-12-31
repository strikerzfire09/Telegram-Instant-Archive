<div align="center">

# 🚀 Telegram Instant Archive

### Your Telegram conversations. Automatically archived. Always accessible locally.

A privacy-focused, local-first desktop application that automatically monitors your selected Telegram channels and groups, archiving messages and supported media directly to your device.

<br/>

![.NET 8](https://img.shields.io/badge/.NET-8-512BD4?logo=dotnet&logoColor=white)
![C#](https://img.shields.io/badge/Language-C%23-239120?logo=csharp&logoColor=white)
![Avalonia](https://img.shields.io/badge/UI-Avalonia-8B5CF6)
![SQLite](https://img.shields.io/badge/Database-SQLite-003B57?logo=sqlite&logoColor=white)
![Platforms](https://img.shields.io/badge/Platforms-Windows%20%7C%20macOS%20%7C%20Linux-2E8B57)
![License](https://img.shields.io/badge/License-Personal%20Use%20Only-red)

<br/>

**🔒 Privacy First · ⚡ Real-Time Archiving · 💾 Local Storage · 🖥️ Cross-Platform**

</div>

---

## 📖 Overview

**Telegram Instant Archive** is a desktop application designed to automatically preserve newly delivered Telegram messages and their supported media.

Select the channels, groups, and supergroups you want to monitor. Once monitoring is enabled, the application captures incoming messages and downloads supported attachments into an organized local archive.

No third-party archive server. No unnecessary cloud storage. Your archived content stays on your device.

> [!IMPORTANT]
> Telegram Instant Archive respects Telegram's protected-content and expiring-message restrictions. Messages marked as protected or temporary are skipped rather than attempting to bypass those restrictions.

---

## ✨ Features

| Feature | Description |
|:---|:---|
| ⚡ **Real-Time Archiving** | Automatically captures newly delivered messages from selected conversations. |
| 📡 **Telegram Integration** | Sign in using your Telegram account and discover joined conversations. |
| 📁 **Automatic Media Downloads** | Download supported images, videos, audio, documents, PDFs, ZIPs, and more. |
| 🔎 **Archive Search** | Search your locally archived conversations. |
| 💾 **SQLite Database** | Store messages, conversation information, attachment metadata, and download states locally. |
| 🔒 **Privacy-Focused** | No third-party archive upload. Your archive remains on your device. |
| 🔔 **Desktop Notifications** | Receive notifications about application activity. |
| 🖥️ **System Tray Integration** | Keep monitoring in the background after closing the main window. |
| 🔄 **Download Recovery** | Recover interrupted downloads when possible. |
| 📦 **ZIP Export** | Export archived media and SQLite metadata together. |
| ⚙️ **Flexible Settings** | Configure attachment categories, download limits, storage caps, and backups. |
| 🌍 **Cross-Platform** | Built using Avalonia UI for Windows, macOS, and Linux. |

---

## 🖼️ Screenshots

<!-- Add application screenshots here -->

Screenshots coming soon.

---

## 🚀 Getting Started

### Requirements

- .NET 8 SDK
- Windows, macOS, or Linux
- An active Telegram account
- Internet connection for Telegram connectivity and media downloads

### 1. Clone the repository

```bash
git clone https://github.com/strikerzfire09/Telegram-Instant-Archive.git

cd Telegram-Instant-Archive
```

### 2. Restore dependencies

```bash
dotnet restore TelegramInstantArchive.sln
```

### 3. Launch the application

**Windows:**

```powershell
dotnet run --project src/TelegramInstantArchive/TelegramInstantArchive.csproj --framework net8.0-windows10.0.17763.0
```

**macOS / Linux:**

```bash
dotnet run --project src/TelegramInstantArchive/TelegramInstantArchive.csproj --framework net8.0
```

---

## 🔑 Telegram Account Setup

If valid API credentials are already available through process environment variables or the existing `.env` file, the app opens directly to Telegram sign-in. Otherwise, the first launch displays **Configure Telegram API**.

1. If prompted, obtain your API ID and API Hash from [Telegram's developer portal](https://my.telegram.org) and enter them in the app. They are stored in the operating-system credential store (Windows Credential Manager, macOS Keychain, or Linux Secret Service).
2. Select **Continue with Telegram**, enter your phone number, and complete Telegram's verification process.
3. Enter your two-step verification password if requested.
4. Navigate to **Monitored Channels** or **Monitored Groups**, select conversations, and enable monitoring.

On Linux, a Secret Service-compatible credential service must be available to save credentials. The app does not fall back to storing credentials in a plain-text file.

### Developer Configuration

Developers preparing their own authorized application distribution can configure Telegram API credentials using environment variables.

1. Copy `.env.example` to `.env`.
2. Configure:

```env
TELEGRAM_API_ID=your_api_id
TELEGRAM_API_HASH=your_api_hash
```

The application checks process environment variables first, then `.env` from the repository root or executable directory, then credentials saved in the operating-system credential store. The actual `.env` file is excluded by `.gitignore`; never commit it.

Process environment variables take precedence.

**Never commit your `.env` file or expose your Telegram API credentials.**

---

## 🏗️ Architecture

Telegram Instant Archive uses a modular architecture built around Telegram connectivity, background monitoring, local storage, and a desktop interface.

```mermaid
flowchart TD
    TG["Telegram MTProto API"]
    WC["WTelegramClient"]
    MON["Monitor & Archive Service"]

    DB[("SQLite Database")]
    FS["Local Media Storage"]

    UI["Avalonia Desktop UI"]
    NOT["Desktop Notifications"]

    TG --> WC
    WC --> MON

    MON --> DB
    MON --> FS

    DB --> UI
    FS --> UI

    MON --> NOT
```

### Technology Stack

| Technology | Purpose |
|:---|:---|
| **C# / .NET 8** | Application framework and core logic |
| **Avalonia UI** | Cross-platform desktop interface |
| **WTelegramClient** | Telegram MTProto client integration |
| **SQLite** | Local database and archive metadata |
| **Mermaid** | Architecture documentation |

WTelegramClient is an independent third-party library and is not maintained by Telegram.

---

## 💾 Local Storage

Your archived content is stored locally.

### Default Locations

| Data | Location |
|:---|:---|
| Media archive and archive database | `archived` under the application executable directory |
| Windows application data | `%LOCALAPPDATA%\TelegramInstantArchive` |
| macOS / Linux application data | OS-specific .NET local application-data directory |
| Telegram sessions, saved accounts, settings, and diagnostics | Inside the application-data directory |
| Database backups | `backups` inside the application-data directory |

The archive location is currently fixed to the executable directory's `archived` folder; the Settings page displays this location.

### Archive Organization

The application organizes archived media into conversation-specific directories.

```text
archived/
│
├── Channels/
│   └── ChannelName [peer ID]/
│       └── Messages/
│           ├── Text/
│           ├── Images/
│           ├── Videos/
│           ├── Audio/
│           └── Documents/
│
└── Groups/
    └── GroupName [peer ID]/
        └── Messages/
            ├── Text/
            ├── Images/
            ├── Videos/
            ├── Audio/
            └── Documents/
```

The exact attachment categories depend on the media received and application settings.

### Available Storage Settings

- Attachment-category preferences.
- Concurrent download limits.
- Storage capacity limits.
- Daily SQLite database backups.
- ZIP archive export.
- Windows startup registration.
- Desktop notifications.

---

## 🔐 Privacy & Security

Privacy is a fundamental design principle of Telegram Instant Archive.

The application is designed to keep archived content on your local device.

### Privacy Principles

- **Local Storage:** Messages, database records, and downloaded media are stored locally.
- **No Archive Upload:** The application does not upload its archive to a third-party archive server.
- **Secure API Credentials:** User-configured Telegram API credentials are stored in the operating-system credential store, never in the app's settings files.
- **Selective Monitoring:** Only conversations explicitly enabled by the user are monitored.
- **Protected Content:** Messages marked with Telegram's `noforwards` restriction are skipped.
- **Expiring Content:** Messages with time-to-live or expiration restrictions are skipped.
- **Sensitive Credentials:** Login codes and passwords are not intentionally written to application diagnostics.

### Important Telegram Compatibility Notes

- Only newly delivered messages from selected conversations are archived.
- The application does not bulk-fetch historical conversation messages.
- Recovery requests are limited to specific messages associated with interrupted downloads.
- Interrupted downloads restart from the beginning when recovery is possible.
- Telegram may apply additional scrutiny to accounts using unofficial client libraries.

Users are responsible for complying with Telegram's terms, applicable privacy regulations, and the rights of other conversation participants.

---

## 🛠️ Building & Testing

For detailed build instructions, platform-specific requirements, and publishing procedures, see:

📘 **[Building Documentation](building.md)**

### Run Tests

```bash
dotnet test TelegramInstantArchive.sln
```

### Build a local app

Run `.\builder.ps1` on Windows or `sh builder.sh` on Linux/macOS, then choose **1** to install for the current user, **2** for a portable single-file app, or **3** for a folder containing the executable and its dependencies. The helper runs tests by default. See [Building Documentation](building.md) for output locations and non-interactive options.

> [!NOTE]
> A distributable MSI/MSIX installer and code signing are not currently included. macOS distributions should be signed and notarized before public distribution.

---

## 🖥️ Platform Support

| Platform | Support | Notes |
|:---|:---:|:---|
| Windows | ✅ | System tray, toast notifications, and startup registration |
| macOS | ✅ | Cross-platform Avalonia interface |
| Linux | ✅ | Cross-platform Avalonia interface |

Windows-specific functionality is not necessarily available on other operating systems.

---

## 📜 Licensing & Usage Rights

**Telegram Instant Archive is source-available software, free for personal and non-commercial use.**

This project is NOT distributed under an OSI-approved Open Source license.

The source code is publicly accessible for inspection, but access to the repository does not grant permission to modify, redistribute, or commercially exploit the software.

### Personal Use — FREE

Individuals may use Telegram Instant Archive free of charge for personal, non-commercial purposes.

| Permission | Personal Use |
|:---|:---:|
| Download and use the application | ✅ |
| Use for personal Telegram archiving | ✅ |
| Inspect publicly available source code | ✅ |
| Educational use | ✅ |
| Commercial or business use | ❌ |
| Modify source code | ❌ |
| Create modified or derivative versions | ❌ |
| Redistribute application binaries | ❌ |
| Republish source code | ❌ |
| Sell or sublicense the application | ❌ |

### Commercial Use — LICENSE REQUIRED

Commercial use requires a separate commercial license and prior written authorization from the copyright holder.

This includes business deployments, paid services, commercial integrations, and other revenue-generating uses.

Commercial licensing terms and pricing are determined separately.

### Source Code Restrictions

Although the repository is public, the following activities are not permitted without prior written authorization:

- Editing or modifying the source code.
- Creating derivative works.
- Redistributing original or modified copies.
- Republishing the application on other repositories or platforms.
- Selling, sublicensing, or commercially distributing the software.

Linking to the official GitHub repository is permitted.

### Official License

The complete licensing terms are available in the repository's [`LICENSE`](LICENSE) file.

**Copyright © 2026 StrikerzFire09. All Rights Reserved.**

For commercial licensing inquiries, contact the repository owner.

---

## 🤝 Contributions

This project is distributed under a custom source-available license.

Public access to the repository does not automatically grant permission to modify or redistribute the software.

If you discover a bug, have a feature suggestion, or want to discuss potential collaboration, you can contact the project owner through GitHub.

---

## ⚠️ Disclaimer

Telegram Instant Archive is an independent third-party application.

It is not affiliated with, endorsed by, or officially supported by Telegram or Telegram Messenger LLP.

Telegram and its associated trademarks belong to their respective owners.

The application uses third-party libraries and Telegram's available client API functionality.

Users are responsible for their own account security and compliance with applicable terms and laws.

---

<div align="center">

## ⭐ Support the Project

Found Telegram Instant Archive useful?

Consider giving the repository a ⭐ on GitHub!

Every star helps more developers and users discover the project.

**Made with C# and .NET.**

[**GitHub Repository**](https://github.com/strikerzfire09/Telegram-Instant-Archive)

**Telegram Instant Archive © 2026 StrikerzFire09**

</div>