# HourDeck Changelog

## v1.0.0
- Autonomous SteamKit2 idling and passwordless Local Steam mode (--stub) running side-by-side.
- QR code and username/password login with Steam Guard / 2FA support and DPAPI-encrypted token storage.
- Up to 32 simultaneous games per account, custom in-game title, persona status, auto-stop timer, and conflict auto-pause.
- System tray integration, launch with Windows, auto-resume on startup, and prevent sleep while idling.
- Streamer mode, per-account event logs, and 8-language localization (EN, RU, ZH, ES, PT, DE, TR, PL).
- Built-in About & Updates panel with release notes, SHA-256 verification, and optional auto-update.

## [1.2.0] - 2026-12-26

### Changed
- **Usable scrollbar thumb:** Added `MinHeight="32"` to the dark minimalist scrollbar `Thumb` so long game lists (300+ titles) never shrink the scrollbar to a tiny dot.
- **Cleaner labels:** Shortened `Auto-stop` label (`Авто-стоп, мин:` / `Auto-stop, min:`) for a tidier account header.

## [1.1.1] - 2026-12-26

### Changed
- **Auto-resume on startup:** When *Continue idling on startup* is enabled, all accounts with selected games now start automatically on boot even if paused before shutdown, with a gentler 1000 ms stagger delay.
- **UI polish:** Shortened auto-update checkbox label so it never clips, cleaned up Markdown symbols in release notes, improved game list scrollbar usability, and highlighted the `32 / 32` game counter when approaching or hitting Steam's limit.
- **Cleanup:** Removed legacy `PureIdle` autostart registry cleanup entry from the installer.

## [1.1.0] - 2026-12-23

### Added
- Added 1 MB log rotation (`error.log.old`) in `CrashLogger` for safe long-term 24/7 operation.
- Added `GameNameHelper` with cross-account game name caching and built-in popular game titles so `Local Steam` shows real names (e.g. `Counter-Strike 2`, `Dota 2`, `PUBG: BATTLEGROUNDS`) instead of `App 730` when Steam is offline or rate-limited.
- Added Steam Store URL slug extraction when importing games by link.
- Added smart tokenized and shorthand alias search (`cs2`, `dota2`, `gta5`, `pubg`, `tf2`, etc.) in the games filter.

## [1.0.1] - 2026-12-23

### Changed
- Migrated configuration directory (`%AppData%\PureIdle` → `%AppData%\HourDeck`), startup registry value (`PureIdle` → `HourDeck`), and DPAPI entropy (`PureIdle_DPAPI_v1` → `HourDeck_DPAPI_v1`) with seamless automatic fallback/migration from `v1.0.0`.
- Cleaned repository root layout by moving `logo.svg`, `NOTICE.md`, `THIRD-PARTY-NOTICES.md`, and `TRADEMARKS.md` into `docs/`.
- Removed unused `.github/FUNDING.yml` template (HourDeck is completely free with no donations).

