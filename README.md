<div align="center">

<img src="docs/logo.svg" width="84" height="84" alt="HourDeck Logo" />

# HourDeck

**Minimalist, clean-protocol Steam hour booster for Windows 10 & 11.**  
Created by **Kuvers**

[Download Installer (.exe)](https://github.com/kuvers/HourDeck/releases/latest/download/HourDeck-Setup.exe) · [Download Portable (.zip)](https://github.com/kuvers/HourDeck/releases/latest/download/HourDeck-win-x64.zip) · [All Releases](https://github.com/kuvers/HourDeck/releases) · [Telegram](https://t.me/HourDeck) · [Report Issue](https://github.com/kuvers/HourDeck/issues)

</div>

## Download & Install

Both editions are self-contained and include the .NET 10 runtime (no extra downloads required):

| Edition | File | Notes |
| :--- | :--- | :--- |
| **Windows Installer** *(Recommended)* | [`HourDeck-Setup.exe`](https://github.com/kuvers/HourDeck/releases/latest/download/HourDeck-Setup.exe) | Installs to `%LocalAppData%\Programs\HourDeck` without admin rights, adds Start Menu shortcut, and supports seamless in-app updates. |
| **Portable Archive** | [`HourDeck-win-x64.zip`](https://github.com/kuvers/HourDeck/releases/latest/download/HourDeck-win-x64.zip) | Download, **Extract All**, open the `HourDeck` folder, and run `HourDeck.exe`. |

> **Windows SmartScreen:** Because release binaries are currently unsigned, Windows may show *"Windows protected your PC"* on first launch. Click **More info → Run anyway**.  
> You can verify any download against its `.sha256` file from [Releases](https://github.com/kuvers/HourDeck/releases):
> ```powershell
> Get-FileHash .\HourDeck-Setup.exe -Algorithm SHA256
> ```
> Updating over an older version preserves all saved accounts, encrypted tokens, game lists, and settings in `%AppData%\HourDeck`.

## Features

- **100% Autonomous:** Zero third-party servers, telemetry, or remote configs.
- **Two Modes Side-by-Side:**
  - **Autonomous (`SteamKit2`):** Multi-account idling without opening the Steam client; works even on private profiles.
  - **Local Steam (No Login):** Uses your active Steam PC client without passwords.
- **Clean Protocol:** No game downloads, no memory injection, and no Steamworks hooks.
- **QR Code & Steam Guard Login:** Sign in once; `RefreshToken` is encrypted locally with Windows DPAPI (passwords are never stored).
- **Smart Auto-Reconnect & Auto-Pause:** Recovers automatically after network drops or Steam maintenance (`5 → 15 → 30 → 60s` backoff) and optionally pauses when you launch a game on your PC.
- **Built-In Updater & Changelog:** Checks GitHub Releases, displays release notes in **About**, verifies SHA-256 checksums, and supports optional auto-updates.
- **Custom In-Game Title & Status:** Switch between Invisible, Online, Away, or Busy anytime and optionally display a custom game name.
- **8 Languages Built-In:** English, Russian, Chinese, Spanish, Portuguese, German, Turkish, and Polish.
- **Lightweight UI:** Compact `760 × 480` dark matte window, per-account event logs, Streamer Mode, system tray integration, and optional launch with Windows.

## Requirements

- Windows 10 or Windows 11 (`x64`)
- No separate .NET runtime required for release builds

## Security & Privacy

- **DPAPI Encryption:** Refresh tokens are encrypted with `DataProtectionScope.CurrentUser` and application entropy in `%AppData%\HourDeck\config.json`.
- **Local Crash Logs:** Stored only on your PC in `%AppData%\HourDeck\error.log` with automatic JWT/token redaction.
- **Steam Notice:** Automated idling is used at your own discretion under Steam's Subscriber Agreement.

## Build from Source

Requires [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows (and [Inno Setup 6](https://jrsoftware.org/isinfo.php) to build `HourDeck-Setup.exe`):

```powershell
dotnet restore HourDeck.sln
dotnet test HourDeck.Tests\HourDeck.Tests.csproj -c Release
dotnet publish HourDeck\HourDeck.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o publish-portable\HourDeck
```

See [docs/architecture.md](docs/architecture.md), [docs/development.md](docs/development.md), and [docs/WINDOWS_RELEASE_CHECKLIST.md](docs/WINDOWS_RELEASE_CHECKLIST.md) for full details.

## License

Copyright (c) 2026 **Kuvers**. All rights reserved.  
Distributed under a source-available proprietary license — see [LICENSE](LICENSE), [NOTICE.md](docs/NOTICE.md), [TRADEMARKS.md](docs/TRADEMARKS.md), and [THIRD-PARTY-NOTICES.md](docs/THIRD-PARTY-NOTICES.md).
