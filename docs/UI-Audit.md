# HourDeck — Hour Booster: Static UI & UX Audit

> **Environment Note:** Performed via static XAML/C#/localization inspection on Linux. Windows WPF Runtime and .NET SDK are not available in this environment, so live visual rendering, compilation, and xUnit execution remain **NOT TESTED** here and must be verified on Windows.

## 1. Visual & UX Fixes Applied (Static)

1. **[FIXED — Static] Distinct Secondary Action Pills (`SubtlePillButton`)** (`HourDeck/App.xaml`, `HourDeck/Views/MainWindow.xaml`)
   - Added `SubtlePillButton` (`Background="#10FFFFFF"`, `BorderBrush="#1CFFFFFF"`, `CornerRadius="7"`, `Padding="10,4"`, `FontSize="11.5"`) and applied it to `BtnRefreshLibrary`, `BtnOpenLogs`, `BtnFaq`, `BtnLangSwitch`, `BtnQuickReconnect`, and `BtnClearLogs` so footer/status-bar controls no longer blend into the background.
2. **[FIXED — Static] Secondary Text Contrast & Typography** (`HourDeck/App.xaml`, `HourDeck/Views/MainWindow.xaml`)
   - Raised `TextSecondary` from `#8B949E` to `#A0AAB6` for improved readability on matte dark surfaces.
   - Polished `FaqOverlay` (`520×405`, header divider, card padding `13,10`, answer text `#C2CBD6` at `12pt` with `LineHeight="17.5"`).
3. **[FIXED — Static] Per-Account Bottom Bar & Clickable `LogsOverlay`** (`HourDeck/Views/MainWindow.xaml`, `HourDeck/Views/MainWindow.xaml.cs`, `HourDeck/ViewModels/AccountVm.cs`)
   - Bottom status bar (`Grid.Row="2"`, height `34`) now tracks the currently selected `AccountVm` (`GetBottomSummary()`), preventing stale events from other accounts.
   - Clicking the bottom status area or `BtnOpenLogs` opens `LogsOverlay` (`520×405`) displaying live per-account `AccountLogEntry` items with severity dot (`Info`/`Warning`/`Error`), `Consolas` timestamp, wrapped message, empty state (`TxtLogsEmpty`), and `Clear` button.
4. **[FIXED — Static] Games List Empty State & Universal Refresh** (`HourDeck/Views/MainWindow.xaml`, `HourDeck/Views/MainWindow.xaml.cs`)
   - Added centered `TxtGamesEmpty` placeholder when a filtered or unpopulated game list has 0 rows.
   - Made `BtnRefreshLibrary` visible for all account types (`Local Steam` and autonomous SteamKit2 accounts).
5. **[FIXED — Static] `UseLayoutRounding="True"`, Keyboard Focus & `Esc` Dismissal** (`HourDeck/App.xaml`, `HourDeck/Views/MainWindow.xaml`, `HourDeck/Views/MainWindow.xaml.cs`)
   - `MainWindow_PreviewKeyDown` dismisses the topmost visible overlay (`LogsOverlay` -> `FaqOverlay` -> `AddAccountOverlay` / `ConfirmOverlay`) on `Esc` without cancelling active auth or closing the app.

## 2. Event Handler & Localization Verification
- **Event Handlers:** All XAML `Click`, `KeyDown`, `SelectionChanged`, `LostFocus`, `MouseLeftButtonDown/Up`, `MouseRightButtonUp`, and `PreviewKeyDown` handlers verified against `MainWindow.xaml.cs`.
- **8 Languages:** `en`, `ru`, `zh`, `es`, `pt`, `de`, `tr`, `pl` verified across all `Lang.T(...)` keys including the 13 new log/empty-state keys.

## 3. DPI & WorkArea Clamping
- `MainWindow_Loaded` clamps `Width` (`760`) and `Height` (`480`) to `SystemParameters.WorkArea - 16` when the logical work area is smaller (e.g. `1366×768` at 175–200% DPI), and `RestoreWindowPosition()` validates saved coordinates against `WorkArea`.
- **Visual DPI rendering (100–200%):** **NOT TESTED** (requires Windows).
