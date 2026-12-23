# HourDeck Changelog

## v1.0.0
- Autonomous SteamKit2 idling and passwordless Local Steam mode (--stub) running side-by-side.
- QR code and username/password login with Steam Guard / 2FA support and DPAPI-encrypted token storage.
- Up to 32 simultaneous games per account, custom in-game title, persona status, auto-stop timer, and conflict auto-pause.
- System tray integration, launch with Windows, auto-resume on startup, and prevent sleep while idling.
- Streamer mode, per-account event logs, and 8-language localization (EN, RU, ZH, ES, PT, DE, TR, PL).
- Built-in About & Updates panel with release notes, SHA-256 verification, and optional auto-update.

## [1.0.1] - 2026-12-23

### Changed
- Migrated configuration directory (`%AppData%\PureIdle` → `%AppData%\HourDeck`), startup registry value (`PureIdle` → `HourDeck`), and DPAPI entropy (`PureIdle_DPAPI_v1` → `HourDeck_DPAPI_v1`) with seamless automatic fallback/migration from `v1.0.0`.
- Cleaned repository root layout by moving `logo.svg`, `NOTICE.md`, `THIRD-PARTY-NOTICES.md`, and `TRADEMARKS.md` into `docs/`.
- Removed unused `.github/FUNDING.yml` template (HourDeck is completely free with no donations).
- Added official Telegram channel link (`https://t.me/HourDeck`) to `README.md`.

