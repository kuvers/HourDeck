# HourDeck Architecture

**Author:** Kuvers  
**Target Framework:** `.NET 10 (net10.0-windows)` / WPF Desktop + Core Class Library + xUnit Tests.

## Solution Layout
- **`HourDeck.Core`** — Platform and UI-independent business logic:
  - `Models/ConfigModels.cs`: `AppConfig`, `AccountConfig`, `GameEntry`, `PersonaMode`, `WorkerState`.
  - `Storage/ConfigStorage.cs`: Atomic JSON persistence (`%AppData%\PureIdle\config.json` + `.bak` fallback) and Windows DPAPI encryption (`DataProtectionScope.CurrentUser` + app entropy).
  - `Services/SteamWorker.cs`: Autonomous `SteamKit2` client lifecycle, exponential reconnect backoff, conflict auto-pause, PICS library fetching (`IsSupportedAppType`: `game`, `application`, `demo`, `beta`), and generation guards (`_runGeneration`, `_libraryFetchGeneration`).
  - `Services/LocalSteamWorker.cs`: Passwordless local Steam mode using `--stub` child processes, `EventWaitHandle` graceful shutdown, `IStubProcess`/`ILocalSteamEnvironment` abstractions, and isolated Steam Community XML library lookup (`OwnedProfile` vs `PrivateProfileFallback` vs `OfflineFallback` vs `NotSignedIn`).
  - `Services/ReconnectPolicy.cs`, `StartupManager.cs`, `SystemHelpers.cs`: Slot/backoff policy, Windows startup registry helper, and sleep-prevention (`SetThreadExecutionState`).
  - `Infrastructure/Lang.cs`, `CrashLogger.cs`: 8-language localization dictionary and JWT-redacting crash logger.
- **`HourDeck`** (`HourDeck.exe`) — WPF UI layer:
  - `App.xaml` / `App.xaml.cs`: Matte dark palette, frozen brushes, single-instance mutex/event handling, and `--stub` child process entrypoint.
  - `ViewModels/AccountVm.cs`: Per-account observable state, elapsed/auto-stop timers, and bounded per-account event log (`Logs`, `AccountLogEntry`, max 150 entries).
  - `Views/MainWindow.xaml` / `MainWindow.xaml.cs`: Compact `760 x 480` window, virtualized account & game lists, and modal overlays (`AddAccountOverlay`, `ConfirmOverlay`, `FaqOverlay`, `LogsOverlay`, `AboutOverlay`, `LangOverlay`).
- **`HourDeck.Tests`** — Automated xUnit test suite covering worker lifecycles, concurrent stop/start races, empty license handling, XML/ACF/VDF parsers, storage DPAPI/atomic recovery, and 8-language localization completeness.
