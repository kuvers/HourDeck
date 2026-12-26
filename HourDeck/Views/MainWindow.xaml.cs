// HourDeck
// Created by Kuvers
// Copyright (c) 2026 Kuvers.
// All rights reserved.

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Media;
using System.Net.NetworkInformation;
using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QRCoder;
using SteamKit2.Authentication;

namespace HourDeck;

public partial class MainWindow : Window
{
    private static readonly System.Windows.Media.Brush MenuBgBrush = FreezeBrush(24, 27, 32, 255);
    private static readonly System.Windows.Media.Brush MenuBorderBrush = FreezeBrush(255, 255, 255, 45);
    private static readonly System.Windows.Media.Brush MenuTextBrush = FreezeBrush(236, 239, 244, 255);
    private static readonly System.Windows.Media.Brush UpdateBlueBrush = FreezeBrush(59, 130, 246, 255);
    private static readonly System.Windows.Media.Brush UpdateMutedBrush = FreezeBrush(160, 170, 182, 255);
    private static readonly System.Windows.Media.Brush UpdateErrorBrush = FreezeBrush(239, 68, 68, 255);

    private static System.Windows.Media.Brush FreezeBrush(byte r, byte g, byte b, byte a)
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private AppConfig _config = new();
    private readonly ObservableCollection<AccountVm> _accounts = [];
    private readonly Dictionary<string, SteamWorker> _workers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (Action<string, WorkerState, string> OnState, Action<string, List<GameEntry>> OnLib)> _workerHandlers = new(StringComparer.OrdinalIgnoreCase);
    private readonly LocalSteamWorker _localWorker = new();
    private Action<WorkerState, string>? _localStateHandler;
    private AccountVm? _localVm;
    private readonly System.Windows.Forms.NotifyIcon _trayIcon;

    private CancellationTokenSource? _authCts;
    private TaskCompletionSource<string>? _guardCodeTcs;
    private volatile bool _reallyClosing;
    private bool _spinnerRunning;
    private readonly Dictionary<Grid, int> _overlayAnimTokens = [];
    private readonly Dictionary<string, CancellationTokenSource> _autoStopTokens = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _sessionUiTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string? _lastErrorAccount;
    private Action? _pendingConfirmAction;
    private bool _isPasswordVisible;
    private EventWaitHandle? _activateEvent;
    private readonly HashSet<string> _pendingToggles = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pendingRefreshes = new(StringComparer.OrdinalIgnoreCase);
    private ReleaseInfo? _availableUpdate;
    private UpdateCheckStatus? _lastUpdateStatus;
    private CancellationTokenSource? _updateCts;
    private bool _isCheckingOrUpdating;
    private string? _embeddedChangelogMarkdown;

    public MainWindow()
    {
        InitializeComponent();

        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Text = "HourDeck",
            Visible = true
        };

        try
        {
            var iconUri = new Uri("pack://application:,,,/Assets/app.ico");
            var streamInfo = System.Windows.Application.GetResourceStream(iconUri);
            if (streamInfo != null)
            {
                using var iconStream = streamInfo.Stream;
                _trayIcon.Icon = new System.Drawing.Icon(iconStream);
            }
        }
        catch { /* fallback without tray icon bitmap */ }

        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
        BuildTrayMenu();

        AccountsList.ItemsSource = _accounts;
        LangPickerItems.ItemsSource = Lang.Supported;

        TxtCustomTitle.TextChanged += (_, _) =>
        {
            TxtCustomTitlePlaceholder.Visibility = string.IsNullOrEmpty(TxtCustomTitle.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
        };

        TxtAppIdInput.TextChanged += (_, _) =>
        {
            TxtAppIdPlaceholder.Visibility = string.IsNullOrEmpty(TxtAppIdInput.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
            if (AccountsList.SelectedItem is AccountVm vm)
                RefreshGamesList(vm);
        };

        _sessionUiTimer.Tick += SessionUiTimer_Tick;
        Loaded += MainWindow_Loaded;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        StartSingleInstanceListener();
        Closing += MainWindow_Closing;
        if (System.Windows.Application.Current is not null)
            System.Windows.Application.Current.SessionEnding += (_, _) => ShutdownCleanly();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        TryEnableWin11Backdrop();

        _config = Storage.Load();

        // Always add pinned Local Steam (passwordless) as first item for 1-click switching
        var localAcc = new AccountConfig { Username = "Local Steam", Games = _config.LocalGames, Library = _config.LocalLibrary };
        _localVm = new AccountVm(localAcc, isLocal: true);
        _accounts.Add(_localVm);
        _localStateHandler = (state, info) =>
        {
            if (_reallyClosing) return;
            Dispatcher.InvokeAsync(() =>
            {
                if (_reallyClosing) return;
                if (_localVm is not null)
                {
                    var prevState = _localVm.State;
                    if (state == WorkerState.Running && _localVm.StartedAtUtc is null)
                    {
                        _localVm.StartedAtUtc = DateTime.UtcNow;
                        ScheduleAutoStop("LOCAL", _config.LocalAutoStopMinutes, () =>
                        {
                            _localWorker.Stop();
                            _config.LocalWasRunning = false;
                            Storage.Save(_config);
                        });
                    }
                    else if (state != WorkerState.Running)
                    {
                        _localVm.StartedAtUtc = null;
                        CancelAutoStop("LOCAL");
                    }
                    _localVm.State = state;

                    if (!string.IsNullOrEmpty(info))
                    {
                        var lvl = state == WorkerState.AuthNeeded
                            ? AccountLogLevel.Error
                            : (prevState == WorkerState.Running && state == WorkerState.Idle
                                ? AccountLogLevel.Warning
                                : AccountLogLevel.Info);
                        LogAccountEvent(_localVm, lvl, info, updateBottomIfSelected: false);
                    }
                }
                if (AccountsList.SelectedItem == _localVm) RefreshSelectedAccountUi(_localVm);
                UpdateBottomStatusBar();
                if (state == WorkerState.AuthNeeded) ShowQuickReconnect("LOCAL");
                else if (state == WorkerState.Running && _lastErrorAccount == "LOCAL") BtnQuickReconnect.Visibility = Visibility.Collapsed;
                UpdateSessionTimerState();
            });
        };
        _localWorker.StateChanged += _localStateHandler;

        foreach (var acc in _config.Accounts)
        {
            var vm = new AccountVm(acc) { DisplayIndex = _accounts.Count(a => !a.IsLocal) + 1, StreamerMode = _config.StreamerMode };
            _accounts.Add(vm);
            AttachWorker(acc);
        }

        _ = RefreshLocalLibraryAsync();
        ChkAutoStart.IsChecked = StartupManager.IsEnabled();
        ChkAutoResume.IsChecked = _config.AutoResumeIdling;
        ChkPreventSleep.IsChecked = _config.PreventSleepWhileIdling;
        ChkAutoUpdate.IsChecked = _config.AutoInstallUpdates;
        var wa = SystemParameters.WorkArea;
        if (wa.Width > 320 && wa.Width - 16 < Width) Width = wa.Width - 16;
        if (wa.Height > 240 && wa.Height - 16 < Height) Height = wa.Height - 16;
        RestoreWindowPosition();
        ApplyStreamerMode();

        if (!string.IsNullOrEmpty(_config.Language))
        {
            Lang.Set(_config.Language);
            ApplyLocalization();
        }
        else
        {
            Lang.Set(Lang.DetectSystemLanguage());
            ApplyLocalization();
            LangOverlay.Visibility = Visibility.Visible;
        }

        if (_accounts.Count > 0)
        {
            var last = !string.IsNullOrEmpty(_config.LastSelectedAccount)
                ? _accounts.FirstOrDefault(a => a.Username.Equals(_config.LastSelectedAccount, StringComparison.OrdinalIgnoreCase))
                : null;
            AccountsList.SelectedItem = last ?? _accounts[0];
        }
        UpdateBottomStatusBar();

        RefreshWorkspaceVisibility();

        if (App.StartMinimized && !string.IsNullOrEmpty(_config.Language))
        {
            SplashOverlay.Visibility = Visibility.Collapsed;
            Hide();
        }

        if (_config.AutoResumeIdling)
            _ = AutoResumeIdlingAsync();

        _ = CheckForUpdatesOnStartupAsync();

        if (!SystemParameters.ClientAreaAnimation)
        {
            SplashOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        await Task.Delay(300);
        if (_reallyClosing) return;
        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        fadeOut.Completed += (_, _) =>
        {
            SplashOverlay.BeginAnimation(OpacityProperty, null);
            SplashOverlay.Visibility = Visibility.Collapsed;
        };
        SplashOverlay.BeginAnimation(OpacityProperty, fadeOut);
    }

    private void TryEnableWin11Backdrop()
    {
        try
        {
            if (Environment.OSVersion.Version.Build < 22000)
                return;

            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1;
            _ = DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        }
        catch { /* Graceful fallback to matte Border on Win 10 */ }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private void DetachWorker(string username)
    {
        if (_workers.Remove(username, out var worker))
        {
            if (_workerHandlers.Remove(username, out var handlers))
            {
                worker.StateChanged -= handlers.OnState;
                worker.LibraryLoaded -= handlers.OnLib;
            }
            try { worker.Dispose(); } catch { }
        }
    }

    private void AttachWorker(AccountConfig acc)
    {
        DetachWorker(acc.Username);
        var worker = new SteamWorker(acc);
        Action<string, WorkerState, string> onState = (user, state, info) =>
        {
            if (_reallyClosing) return;
            Dispatcher.InvokeAsync(() =>
            {
                if (_reallyClosing || !_workers.TryGetValue(user, out var active) || !ReferenceEquals(active, worker))
                    return;
                var vm = _accounts.FirstOrDefault(a => a.Username.Equals(user, StringComparison.OrdinalIgnoreCase));
                var prevState = vm?.State;
                if (vm is not null)
                {
                    if (state == WorkerState.Running && vm.StartedAtUtc is null)
                    {
                        vm.StartedAtUtc = DateTime.UtcNow;
                        ScheduleAutoStop(user, vm.Config.AutoStopMinutes, () =>
                        {
                            if (_workers.TryGetValue(user, out var w))
                                w.Stop();
                            vm.Config.WasRunning = false;
                            Storage.Save(_config);
                        });
                    }
                    else if (state != WorkerState.Running)
                    {
                        vm.StartedAtUtc = null;
                        CancelAutoStop(user);
                    }
                    vm.State = state;
                }

                if (AccountsList.SelectedItem is AccountVm selected &&
                    selected.Username.Equals(user, StringComparison.OrdinalIgnoreCase))
                {
                    RefreshSelectedAccountUi(selected);
                }

                var label = vm?.DisplayName ?? user;
                if (!string.IsNullOrEmpty(info))
                {
                    var lvl = state == WorkerState.AuthNeeded
                        ? AccountLogLevel.Error
                        : state is WorkerState.Reconnecting or WorkerState.ReplacedElsewhere
                            ? AccountLogLevel.Warning
                            : AccountLogLevel.Info;
                    LogAccountEvent(vm, lvl, info, updateBottomIfSelected: false);
                }
                UpdateBottomStatusBar();

                if (state == WorkerState.AuthNeeded && prevState != WorkerState.AuthNeeded)
                {
                    try { SystemSounds.Asterisk.Play(); } catch { }
                    if (!IsVisible)
                        _trayIcon.ShowBalloonTip(2500, "HourDeck", $"{label}: {Lang.T("status_auth_needed")}", System.Windows.Forms.ToolTipIcon.Warning);
                }
                if (state is WorkerState.AuthNeeded or WorkerState.ReplacedElsewhere)
                    ShowQuickReconnect(user);
                else if (state == WorkerState.Running && string.Equals(_lastErrorAccount, user, StringComparison.OrdinalIgnoreCase))
                    BtnQuickReconnect.Visibility = Visibility.Collapsed;
                UpdateSessionTimerState();
            });
        };
        Action<string, List<GameEntry>> onLib = (user, library) =>
        {
            if (_reallyClosing) return;
            Dispatcher.InvokeAsync(() =>
            {
                if (_reallyClosing || !_workers.TryGetValue(user, out var active) || !ReferenceEquals(active, worker))
                    return;
                var target = _config.Accounts.FirstOrDefault(a => a.Username.Equals(user, StringComparison.OrdinalIgnoreCase));
                if (target is null) return;
                target.Library = library;
                foreach (var g in target.Games)
                {
                    if (library.FirstOrDefault(l => l.AppId == g.AppId) is { } match)
                        g.Name = match.Name;
                }
                Storage.Save(_config);
                var vm = _accounts.FirstOrDefault(a => a.Username.Equals(user, StringComparison.OrdinalIgnoreCase));
                if (library.Count == 0)
                    LogAccountEvent(vm, AccountLogLevel.Warning, Lang.T("log_lib_empty"));
                else
                    LogAccountEvent(vm, AccountLogLevel.Info, string.Format(Lang.T("log_lib_updated"), library.Count));
                if (AccountsList.SelectedItem is AccountVm selected &&
                    selected.Username.Equals(user, StringComparison.OrdinalIgnoreCase))
                {
                    RefreshGamesList(selected);
                }
            });
        };
        worker.StateChanged += onState;
        worker.LibraryLoaded += onLib;
        _workers[acc.Username] = worker;
        _workerHandlers[acc.Username] = (onState, onLib);
    }

    private void BuildTrayMenu()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add(Lang.T("tray_show"), null, (_, _) => RestoreFromTray());
        menu.Items.Add(Lang.T("tray_exit"), null, (_, _) =>
        {
            _reallyClosing = true;
            Close();
        });
        var oldMenu = _trayIcon.ContextMenuStrip;
        _trayIcon.ContextMenuStrip = menu;
        oldMenu?.Dispose();
    }

    private void ApplyLocalization()
    {
        LblAccountsHeader.Text = Lang.T("accounts");
        BtnAddAccount.Content = Lang.T("add_account");
        ChkAutoStart.Content = Lang.T("opt_autostart");
        ChkAutoResume.Content = Lang.T("opt_autoresume");
        ChkPreventSleep.Content = Lang.T("opt_preventsleep");
        BtnStreamerMode.ToolTip = Lang.T("streamer_mode");
        BtnCopyAllIds.ToolTip = Lang.T("copy_all_ids");
        LblConfirmTitle.Text = Lang.T("confirm_delete_title");
        BtnConfirmOk.Content = Lang.T("confirm_btn");
        BtnConfirmCancel.Content = Lang.T("cancel_btn");
        LblAutoStop.Text = Lang.T("autostop_label");
        BtnQuickReconnect.Content = Lang.T("reconnect_btn");
        BtnEmptyAdd.Content = Lang.T("add_account");
        LblNoAccountTitle.Text = Lang.T("no_account_title");
        LblNoAccountSub.Text = Lang.T("no_account_sub");
        ChkAutoPause.Content = Lang.T("autopause");
        ChkAutoPause.ToolTip = Lang.T("autopause_tip");
        TxtAppIdPlaceholder.Text = Lang.T("add_game_hint");
        BtnAppIdHelp.ToolTip = Lang.T("appid_help_tip");
        if (System.Windows.Application.Current is not null)
            System.Windows.Application.Current.Resources["CopyIdTipText"] = Lang.T("copy_id_tip");
        TxtAppIdHelpBody.Text = Lang.T("appid_help_body");
        BtnAddGame.Content = Lang.T("add_btn");
        BtnRemoveAccount.Content = Lang.T("remove_account");
        BtnLangSwitch.Content = Lang.Current.ToUpperInvariant();
        if (TxtBottomStatus.Text == "Ready" || string.IsNullOrEmpty(TxtBottomStatus.Text))
            TxtBottomStatus.Text = Lang.T("status_ready");

        LblLoginTitle.Text = Lang.T("login_title");
        BtnTabQr.Content = Lang.T("tab_qr");
        BtnTabCreds.Content = Lang.T("tab_creds");
        LblQrHint.Text = Lang.T("qr_hint");
        LblUsername.Text = Lang.T("username");
        LblPassword.Text = Lang.T("password");
        BtnDoLogin.Content = Lang.T("sign_in");
        LblGuardCode.Text = Lang.T("guard_code");
        BtnSubmitGuard.Content = Lang.T("submit_code");

        BtnOpenLogs.Content = Lang.T("logs_btn");
        LblLogsTitle.Text = Lang.T("logs_title");
        TxtLogsEmpty.Text = Lang.T("logs_empty");
        BtnClearLogs.Content = Lang.T("logs_clear");
        BtnCloseLogs.Content = Lang.T("close");
        BtnFaq.Content = Lang.T("faq_btn");
        LblFaqTitle.Text = Lang.T("faq_title");
        BtnCloseFaq.Content = Lang.T("close");
        TxtBtnAbout.Text = Lang.T("about_btn");
        LblAboutTitle.Text = Lang.T("about_title");
        var verStr = UpdateService.FormatVersion(GetCurrentAppVersion());
        TxtAboutVersion.Text = string.Format(Lang.T("about_version"), verStr);
        TxtAboutAuthor.Text = Lang.T("about_author");
        TxtAboutPurpose.Text = Lang.T("about_purpose");
        TxtAboutCopyright.Text = Lang.T("about_copyright");
        BtnCheckUpdates.Content = Lang.T("update_check_btn");
        ChkAutoUpdate.Content = Lang.T("update_auto_chk");
        BtnDownloadUpdate.Content = Lang.T("update_download_btn");
        BtnCloseAbout.Content = Lang.T("close");
        RefreshAboutUpdateUi();
        TxtCustomTitlePlaceholder.Text = Lang.T("custom_title_hint");
        BtnRefreshLibrary.Content = Lang.T("refresh_lib");
        TxtGamesEmpty.Text = Lang.T("games_empty");
        TxtLocalLibraryBanner.Text = Lang.T("local_offline_banner");
        FaqList.ItemsSource = Enumerable.Range(1, 13)
            .Select(i => new FaqItem(Lang.T($"faq_q{i}"), Lang.T($"faq_a{i}")))
            .ToList();

        foreach (var vm in _accounts)
            vm.UpdateSubText();

        if (AccountsList.SelectedItem is AccountVm selected)
            RefreshSelectedAccountUi(selected);

        UpdateBottomStatusBar();
        BuildTrayMenu();
    }

    private void RefreshWorkspaceVisibility()
    {
        bool hasSelection = AccountsList.SelectedItem is AccountVm;
        EmptyStatePanel.Visibility = hasSelection ? Visibility.Collapsed : Visibility.Visible;
        AccountControlPanel.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshSelectedAccountUi(AccountVm vm)
    {
        TxtSelectedUser.Text = vm.DisplayName;
        TxtSelectedStatus.Text = vm.SubText;

        bool isRunning = vm.State is WorkerState.Running or WorkerState.Connecting or WorkerState.Reconnecting;
        BtnStartPause.Content = isRunning ? Lang.T("pause") : Lang.T("start");

        BtnPersonaToggle.Visibility = vm.IsLocal ? Visibility.Collapsed : Visibility.Visible;
        ChkAutoPause.Visibility = vm.IsLocal ? Visibility.Collapsed : Visibility.Visible;
        CustomTitleRow.Visibility = vm.IsLocal ? Visibility.Collapsed : Visibility.Visible;
        BtnRemoveAccount.Visibility = vm.IsLocal ? Visibility.Collapsed : Visibility.Visible;
        BtnRefreshLibrary.Visibility = Visibility.Visible;

        var key = vm.IsLocal ? "LOCAL" : vm.Username;
        BtnStartPause.IsEnabled = !_pendingToggles.Contains(key);
        BtnRefreshLibrary.IsEnabled = !_pendingRefreshes.Contains(key);

        BtnPersonaToggle.Content = vm.Config.Persona switch
        {
            PersonaMode.Online => Lang.T("persona_online"),
            PersonaMode.Away => Lang.T("persona_away"),
            PersonaMode.Busy => Lang.T("persona_busy"),
            _ => Lang.T("persona_invisible")
        };
        ChkAutoPause.IsChecked = vm.Config.AutoPauseOnConflict;

        UpdateConnectingSpinner(vm.State is WorkerState.Connecting or WorkerState.Reconnecting);
        RefreshGamesList(vm);
    }

    // --- Window & Tray Events ---

    private void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (AccountControlPanel.Visibility == Visibility.Visible)
            {
                TxtAppIdInput.Focus();
                e.Handled = true;
            }
            return;
        }

        if (e.Key != Key.Escape)
            return;

        if (AppIdHelpPopup.IsOpen)
        {
            AppIdHelpPopup.IsOpen = false;
            e.Handled = true;
            return;
        }

        if (ConfirmOverlay.Visibility == Visibility.Visible)
        {
            HideOverlay(ConfirmOverlay);
            _pendingConfirmAction = null;
            e.Handled = true;
            return;
        }

        if (AboutOverlay.Visibility == Visibility.Visible)
        {
            HideOverlay(AboutOverlay);
            e.Handled = true;
        }
        else if (LogsOverlay.Visibility == Visibility.Visible)
        {
            HideOverlay(LogsOverlay);
            e.Handled = true;
        }
        else if (FaqOverlay.Visibility == Visibility.Visible)
        {
            HideOverlay(FaqOverlay);
            e.Handled = true;
        }
        else if (AddAccountOverlay.Visibility == Visibility.Visible)
        {
            HideOverlay(AddAccountOverlay);
            e.Handled = true;
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseToTray_Click(object sender, RoutedEventArgs e)
    {
        UpdateConnectingSpinner(false);
        _sessionUiTimer.Stop();
        Hide();
        GC.Collect(0, GCCollectionMode.Optimized);
        SystemHelpers.TrimWorkingSet();
        _trayIcon.ShowBalloonTip(1500, "HourDeck", Lang.T("minimized_tray"), System.Windows.Forms.ToolTipIcon.None);
    }

    private void RestoreFromTray()
    {
        if (_reallyClosing) return;
        try
        {
            Dispatcher.Invoke(() =>
            {
                if (_reallyClosing) return;
                Show();
                WindowState = WindowState.Normal;
                Activate();
                if (AccountsList.SelectedItem is AccountVm vm)
                    UpdateConnectingSpinner(vm.State is WorkerState.Connecting or WorkerState.Reconnecting);
                UpdateSessionTimerState();
            });
        }
        catch (TaskCanceledException) { /* dispatcher shutting down */ }
        catch (InvalidOperationException) { /* window closing */ }
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_reallyClosing)
        {
            e.Cancel = true;
            UpdateConnectingSpinner(false);
            _sessionUiTimer.Stop();
            Hide();
            GC.Collect(0, GCCollectionMode.Optimized);
            SystemHelpers.TrimWorkingSet();
            return;
        }

        ShutdownCleanly();
    }

    // --- Language Selection ---

    private void PickFirstRunLanguage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string code })
        {
            Lang.Set(code);
            _config.Language = code;
            Storage.Save(_config);
            ApplyLocalization();
            LangOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void OpenLanguageMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn) return;
        var menu = new System.Windows.Controls.ContextMenu
        {
            Background = MenuBgBrush,
            BorderBrush = MenuBorderBrush,
            BorderThickness = new Thickness(1)
        };

        foreach (var lang in Lang.Supported)
        {
            var isCurrent = lang.Code == Lang.Current;
            var item = new System.Windows.Controls.MenuItem
            {
                Header = isCurrent ? $"✓  {lang.NativeName}" : $"    {lang.NativeName}",
                Foreground = MenuTextBrush,
                Tag = lang.Code
            };
            item.Click += (_, _) =>
            {
                Lang.Set(lang.Code);
                _config.Language = lang.Code;
                Storage.Save(_config);
                ApplyLocalization();
            };
            menu.Items.Add(item);
        }

        menu.PlacementTarget = btn;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.IsOpen = true;
    }

    // --- Account & Game Controls ---

    private void AccountsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RefreshWorkspaceVisibility();
        if (AccountsList.SelectedItem is AccountVm vm)
        {
            AppIdHelpPopup.IsOpen = false;
            TxtAppIdInput.Clear();
            TxtCustomTitle.Text = vm.IsLocal ? string.Empty : vm.Config.CustomGameTitle;
            TxtAutoStopMin.Text = (vm.IsLocal ? _config.LocalAutoStopMinutes : vm.Config.AutoStopMinutes).ToString();
            if (!string.Equals(_config.LastSelectedAccount, vm.Username, StringComparison.OrdinalIgnoreCase))
            {
                _config.LastSelectedAccount = vm.Username;
                Storage.Save(_config);
            }
            RefreshSelectedAccountUi(vm);
            if (LogsOverlay.Visibility == Visibility.Visible)
            {
                TxtLogsAccount.Text = vm.DisplayName;
                LogsList.ItemsSource = vm.Logs;
                TxtLogsEmpty.Visibility = vm.Logs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        UpdateBottomStatusBar();
    }

    private async void ToggleStartPause_Click(object sender, RoutedEventArgs e)
    {
        if (AccountsList.SelectedItem is not AccountVm vm) return;
        var key = vm.IsLocal ? "LOCAL" : vm.Username;
        if (!_pendingToggles.Add(key)) return;

        BtnStartPause.IsEnabled = false;
        try
        {
            if (vm.IsLocal)
            {
                if (_localWorker.IsRunning)
                {
                    await _localWorker.StopAsync();
                    _config.LocalWasRunning = false;
                    LogAccountEvent(vm, AccountLogLevel.Info, Lang.T("log_paused"));
                }
                else
                {
                    LogAccountEvent(vm, AccountLogLevel.Info, string.Format(Lang.T("log_started"), vm.Config.Games.Count));
                    await _localWorker.StartAsync(vm.Config.Games);
                    _config.LocalWasRunning = _localWorker.IsRunning;
                }
                Storage.Save(_config);
                return;
            }

            if (!_workers.TryGetValue(vm.Username, out var worker)) return;

            if (vm.State is WorkerState.Running or WorkerState.Connecting or WorkerState.Reconnecting)
            {
                await worker.StopAsync();
                vm.Config.WasRunning = false;
                LogAccountEvent(vm, AccountLogLevel.Info, Lang.T("log_paused"));
            }
            else
            {
                vm.Config.WasRunning = true;
                LogAccountEvent(vm, AccountLogLevel.Info, string.Format(Lang.T("log_started"), vm.Config.Games.Count));
                await worker.StartAsync();
            }
            Storage.Save(_config);
        }
        finally
        {
            _pendingToggles.Remove(key);
            if (AccountsList.SelectedItem is AccountVm current &&
                (current.IsLocal ? "LOCAL" : current.Username).Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                BtnStartPause.IsEnabled = true;
                RefreshSelectedAccountUi(current);
            }
        }
    }

    private void ChkAutoStart_Click(object sender, RoutedEventArgs e)
    {
        var want = ChkAutoStart.IsChecked == true;
        if (!StartupManager.SetEnabled(want))
            ChkAutoStart.IsChecked = StartupManager.IsEnabled();
    }

    private void ChkAutoResume_Click(object sender, RoutedEventArgs e)
    {
        _config.AutoResumeIdling = ChkAutoResume.IsChecked == true;
        Storage.Save(_config);
    }

    private async Task AutoResumeIdlingAsync()
    {
        try
        {
            foreach (var acc in _config.Accounts.Where(a => a.Games.Count > 0).ToList())
            {
                if (_reallyClosing) return;
                if (_pendingToggles.Contains(acc.Username))
                    continue;
                if (_workers.TryGetValue(acc.Username, out var worker))
                {
                    acc.WasRunning = true;
                    worker.Start();
                    await Task.Delay(1000);
                }
            }

            if (_config.LocalGames.Count > 0)
            {
                // On Windows boot, Steam PC client may take 10-30s to sign in
                for (int attempt = 0; attempt < 6 && !_reallyClosing && _config.LocalWasRunning && !_localWorker.IsRunning; attempt++)
                {
                    var (_, activeUser) = LocalSteamWorker.GetLocalSteamInfo();
                    if (activeUser > 0)
                    {
                        if (!_reallyClosing && _config.LocalWasRunning && !_localWorker.IsRunning && !_pendingToggles.Contains("LOCAL"))
                            _localWorker.Start(_config.LocalGames);
                        break;
                    }
                    await Task.Delay(10000);
                }
            }
        }
        catch (Exception ex)
        {
            CrashLogger.Log("AutoResumeIdling", ex);
        }
    }

    private int _cleanedUpFlag;

    private void ShutdownCleanly()
    {
        if (Interlocked.Exchange(ref _cleanedUpFlag, 1) != 0)
            return;

        _reallyClosing = true;

        try
        {
            _sessionUiTimer.Stop();
            _sessionUiTimer.Tick -= SessionUiTimer_Tick;
        }
        catch { }
        foreach (var cts in _autoStopTokens.Values)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
        _autoStopTokens.Clear();

        try
        {
            _config.WindowLeft = Left;
            _config.WindowTop = Top;
            Storage.Save(_config);
        }
        catch { }

        try { SystemHelpers.SetPreventSleep(false); } catch { }
        try { NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged; } catch { }
        try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
        try { _activateEvent?.Dispose(); } catch { }

        try { UpdateConnectingSpinner(false); } catch { }
        try { CancelAndDisposeAuthCts(); } catch { }
        try { _updateCts?.Cancel(); _updateCts?.Dispose(); _updateCts = null; } catch { }
        if (_localStateHandler is not null)
        {
            try { _localWorker.StateChanged -= _localStateHandler; } catch { }
            _localStateHandler = null;
        }
        try { _localWorker.Dispose(); } catch { }

        foreach (var key in _workers.Keys.ToList())
            DetachWorker(key);

        try { _trayIcon.Visible = false; } catch { }
        try { _trayIcon.Dispose(); } catch { }
    }

    private async void RefreshLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (AccountsList.SelectedItem is not AccountVm vm) return;
        if (vm.IsLocal)
        {
            await RefreshLocalLibraryAsync(manual: true);
            return;
        }

        if (!_pendingRefreshes.Add(vm.Username)) return;
        BtnRefreshLibrary.IsEnabled = false;
        try
        {
            if (vm.State != WorkerState.Running || !_workers.TryGetValue(vm.Username, out var worker))
            {
                LogAccountEvent(vm, AccountLogLevel.Warning, Lang.T("log_lib_need_start"));
                return;
            }

            LogAccountEvent(vm, AccountLogLevel.Info, Lang.T("log_lib_refreshing"));
            var ok = await worker.RefreshLibraryAsync();
            if (!ok)
                LogAccountEvent(vm, AccountLogLevel.Warning, Lang.T("log_lib_need_start"));
        }
        finally
        {
            _pendingRefreshes.Remove(vm.Username);
            if (AccountsList.SelectedItem == vm)
                BtnRefreshLibrary.IsEnabled = true;
        }
    }

    private async Task RefreshLocalLibraryAsync(bool manual = false)
    {
        if (_localVm is null) return;
        if (!_pendingRefreshes.Add("LOCAL")) return;

        if (AccountsList.SelectedItem == _localVm)
            BtnRefreshLibrary.IsEnabled = false;

        try
        {
            if (manual)
                LogAccountEvent(_localVm, AccountLogLevel.Info, Lang.T("log_lib_refreshing"));

            var result = await LocalSteamWorker.FetchLocalLibraryDetailedAsync();
            _localVm.LocalSource = result.Source;
            bool changed = false;

            if (result.Source == LocalLibrarySource.OwnedProfile)
            {
                _config.LocalLibrarySteamId = result.ActiveUserId;
                _config.LocalLibrary = result.Games;
                _localVm.Config.Library = result.Games;
                changed = true;
                if (result.Games.Count == 0)
                    LogAccountEvent(_localVm, AccountLogLevel.Warning, Lang.T("log_lib_empty"));
                else
                    LogAccountEvent(_localVm, AccountLogLevel.Info, string.Format(Lang.T("log_lib_updated"), result.Games.Count));
            }
            else if (result.Source == LocalLibrarySource.PrivateProfileFallback)
            {
                if (_config.LocalLibrarySteamId != result.ActiveUserId || _localVm.Config.Library.Count > 0)
                {
                    _config.LocalLibrarySteamId = result.ActiveUserId;
                    _config.LocalLibrary = [];
                    _localVm.Config.Library = [];
                    changed = true;
                }
                LogAccountEvent(_localVm, AccountLogLevel.Warning, Lang.T("log_lib_private"));
            }
            else if (result.Source == LocalLibrarySource.OfflineFallback)
            {
                if (_config.LocalLibrarySteamId != result.ActiveUserId)
                {
                    _config.LocalLibrarySteamId = result.ActiveUserId;
                    _config.LocalLibrary = [];
                    _localVm.Config.Library = [];
                    changed = true;
                }
                LogAccountEvent(_localVm, AccountLogLevel.Warning, Lang.T("log_lib_offline"));
            }
            else
            {
                if (_config.LocalLibrarySteamId != 0 || _localVm.Config.Library.Count > 0)
                {
                    _config.LocalLibrarySteamId = 0;
                    _config.LocalLibrary = [];
                    _localVm.Config.Library = [];
                    changed = true;
                }
                if (manual)
                    LogAccountEvent(_localVm, AccountLogLevel.Warning, Lang.T("local_err_nosteam"));
            }

            if (changed)
            {
                foreach (var g in _localVm.Config.Games)
                {
                    if (_localVm.Config.Library.FirstOrDefault(l => l.AppId == g.AppId) is { } match)
                        g.Name = match.Name;
                }
                Storage.Save(_config);
            }
            if (AccountsList.SelectedItem == _localVm)
                RefreshGamesList(_localVm);
        }
        finally
        {
            _pendingRefreshes.Remove("LOCAL");
            if (AccountsList.SelectedItem == _localVm)
                BtnRefreshLibrary.IsEnabled = true;
        }
    }

    private void TogglePersona_Click(object sender, RoutedEventArgs e)
    {
        if (AccountsList.SelectedItem is not AccountVm vm) return;
        vm.Config.Persona = (PersonaMode)(((int)vm.Config.Persona + 1) % 4);
        Storage.Save(_config);
        RefreshSelectedAccountUi(vm);
        if (vm.IsLocal && _localWorker.IsRunning)
            _localWorker.Start(vm.Config.Games);
        else if (!vm.IsLocal && _workers.TryGetValue(vm.Username, out var worker))
            worker.UpdateGamesAndStatus();
    }

    private void SessionUiTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsVisible)
        {
            _sessionUiTimer.Stop();
            return;
        }

        foreach (var vm in _accounts)
        {
            if (vm.State == WorkerState.Running)
                vm.UpdateSubText();
        }

        if (AccountsList.SelectedItem is AccountVm selected && selected.State == WorkerState.Running)
        {
            TxtSelectedStatus.Text = selected.SubText;
            UpdateBottomStatusBar();
        }
    }

    private void UpdateSessionTimerState()
    {
        UpdateTrayAndPowerState();
        bool anyRunning = _accounts.Any(a => a.State == WorkerState.Running);
        if (IsVisible && anyRunning)
        {
            if (!_sessionUiTimer.IsEnabled) _sessionUiTimer.Start();
        }
        else
        {
            if (_sessionUiTimer.IsEnabled) _sessionUiTimer.Stop();
        }
    }

    private void ScheduleAutoStop(string key, int minutes, Action stopAction)
    {
        CancelAutoStop(key);
        minutes = Math.Clamp(minutes, 0, 43200);
        var targetVm = key == "LOCAL"
            ? _localVm
            : _accounts.FirstOrDefault(a => a.Username.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (minutes <= 0)
        {
            if (targetVm is not null) targetVm.AutoStopAtUtc = null;
            return;
        }
        if (targetVm is not null)
            targetVm.AutoStopAtUtc = DateTime.UtcNow.AddMinutes(minutes);

        var cts = new CancellationTokenSource();
        _autoStopTokens[key] = cts;
        var ct = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(minutes), ct);
                if (ct.IsCancellationRequested || _reallyClosing) return;
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_reallyClosing) return;
                    stopAction();
                    LogAccountEvent(targetVm, AccountLogLevel.Info, string.Format(Lang.T("autostop_triggered"), minutes));
                });
            }
            catch (OperationCanceledException) { }
        }, ct);
    }

    private void CancelAutoStop(string key)
    {
        var targetVm = key == "LOCAL"
            ? _localVm
            : _accounts.FirstOrDefault(a => a.Username.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (targetVm is not null)
            targetVm.AutoStopAtUtc = null;

        if (_autoStopTokens.Remove(key, out var old))
        {
            try { old.Cancel(); } catch { }
            old.Dispose();
        }
    }

    private void ShowQuickReconnect(string accountKey)
    {
        _lastErrorAccount = accountKey;
        BtnQuickReconnect.Visibility = Visibility.Visible;
    }

    private void QuickReconnect_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_lastErrorAccount)) return;
        BtnQuickReconnect.Visibility = Visibility.Collapsed;

        if (_lastErrorAccount == "LOCAL")
        {
            _config.LocalWasRunning = true;
            Storage.Save(_config);
            _localWorker.Start(_config.LocalGames);
            return;
        }

        if (_workers.TryGetValue(_lastErrorAccount, out var worker))
        {
            var vm = _accounts.FirstOrDefault(a => a.Username.Equals(_lastErrorAccount, StringComparison.OrdinalIgnoreCase));
            if (vm is not null && vm.State == WorkerState.AuthNeeded)
            {
                AccountsList.SelectedItem = vm;
                OpenAddAccount_Click(sender, e);
                return;
            }

            if (vm is not null)
            {
                vm.Config.WasRunning = true;
                Storage.Save(_config);
            }
            worker.Start();
        }
    }

    private void TxtAutoStopMin_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            TxtAutoStopMin_Save(sender, e);
    }

    private void TxtAutoStopMin_Save(object sender, RoutedEventArgs e)
    {
        if (AccountsList.SelectedItem is not AccountVm vm) return;
        if (!int.TryParse(TxtAutoStopMin.Text.Trim(), out int mins))
            mins = 0;
        mins = Math.Clamp(mins, 0, 43200);

        TxtAutoStopMin.Text = mins.ToString();
        if (vm.IsLocal)
        {
            if (_config.LocalAutoStopMinutes == mins) return;
            _config.LocalAutoStopMinutes = mins;
            Storage.Save(_config);
            if (_localWorker.IsRunning)
            {
                ScheduleAutoStop("LOCAL", mins, () =>
                {
                    _localWorker.Stop();
                    _config.LocalWasRunning = false;
                    Storage.Save(_config);
                });
            }
        }
        else
        {
            if (vm.Config.AutoStopMinutes == mins) return;
            vm.Config.AutoStopMinutes = mins;
            Storage.Save(_config);
            if (vm.State == WorkerState.Running && _workers.TryGetValue(vm.Username, out var w))
            {
                ScheduleAutoStop(vm.Username, mins, () =>
                {
                    w.Stop();
                    vm.Config.WasRunning = false;
                    Storage.Save(_config);
                });
            }
        }
    }

    private void TxtCustomTitle_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            TxtCustomTitle_Save(sender, e);
    }

    private void TxtCustomTitle_Save(object sender, RoutedEventArgs e)
    {
        if (AccountsList.SelectedItem is not AccountVm vm || vm.IsLocal) return;
        var val = TxtCustomTitle.Text.Trim();
        if (vm.Config.CustomGameTitle == val) return;
        vm.Config.CustomGameTitle = val;
        Storage.Save(_config);
        if (_workers.TryGetValue(vm.Username, out var worker))
            worker.UpdateGamesAndStatus();
    }

    private void ChkAutoPause_Click(object sender, RoutedEventArgs e)
    {
        if (AccountsList.SelectedItem is not AccountVm vm) return;
        vm.Config.AutoPauseOnConflict = ChkAutoPause.IsChecked == true;
        Storage.Save(_config);
    }

    private void AppIdHelp_Click(object sender, RoutedEventArgs e)
    {
        AppIdHelpPopup.IsOpen = !AppIdHelpPopup.IsOpen;
    }

    private void TxtAppIdInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            AddGame_Click(sender, e);
    }

    private void RefreshGamesList(AccountVm vm)
    {
        var filter = TxtAppIdInput.Text.Trim();

        var nameIndex = GameNameHelper.BuildNameIndex(_config, vm.Config.Library);
        var merged = new Dictionary<uint, GameRowVm>();
        foreach (var g in vm.Config.Games)
        {
            var displayName = GameNameHelper.ResolveGameName(g.AppId, nameIndex, g.Name);
            merged[g.AppId] = new GameRowVm(g.AppId, displayName, true, FormatPlaytime(g.PlaytimeMinutes, g.TargetHours));
        }
        foreach (var l in vm.Config.Library)
        {
            if (!merged.ContainsKey(l.AppId))
            {
                var displayName = GameNameHelper.ResolveGameName(l.AppId, nameIndex, l.Name);
                merged[l.AppId] = new GameRowVm(l.AppId, displayName, false, FormatPlaytime(l.PlaytimeMinutes, l.TargetHours));
            }
        }

        var rows = merged.Values
            .Where(r => GameNameHelper.MatchesSearch(r.Name, r.AppId, filter))
            .OrderByDescending(r => r.IsSelected)
            .ThenByDescending(r => vm.Config.Games.FirstOrDefault(g => g.AppId == r.AppId)?.PlaytimeMinutes
                ?? vm.Config.Library.FirstOrDefault(l => l.AppId == r.AppId)?.PlaytimeMinutes ?? 0)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        GamesList.ItemsSource = rows;
        LocalLibraryBanner.Visibility = vm.IsLocal && vm.LocalSource == LocalLibrarySource.OfflineFallback && vm.Config.Library.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (rows.Count == 0)
        {
            TxtGamesEmpty.Text = vm.IsLocal && string.IsNullOrEmpty(filter)
                ? vm.LocalSource switch
                {
                    LocalLibrarySource.PrivateProfileFallback => Lang.T("local_private_empty"),
                    LocalLibrarySource.OfflineFallback => Lang.T("local_offline_empty"),
                    LocalLibrarySource.NotSignedIn => Lang.T("local_notsignedin_empty"),
                    _ => Lang.T("games_empty")
                }
                : Lang.T("games_empty");
            TxtGamesEmpty.Visibility = Visibility.Visible;
        }
        else
        {
            TxtGamesEmpty.Visibility = Visibility.Collapsed;
        }
        int maxSlots = ReconnectPolicy.GetMaxGameSlots(vm.IsLocal ? null : vm.Config.CustomGameTitle);
        TxtGameCount.Text = vm.Config.Library.Count > 0 ? $"{vm.Config.Games.Count} / {maxSlots} ({vm.Config.Library.Count})" : $"{vm.Config.Games.Count} / {maxSlots}";
        var selectedCount = vm.Config.Games.Count;
        TxtGameCount.Foreground = selectedCount >= 32
            ? UpdateErrorBrush
            : selectedCount >= 28
                ? FreezeBrush(245, 158, 11, 255)
                : (System.Windows.Media.Brush)FindResource("TextSecondary");
    }

    private void ToggleGameSelection_Click(object sender, RoutedEventArgs e)
    {
        if (AccountsList.SelectedItem is not AccountVm vm) return;
        if (sender is not System.Windows.Controls.CheckBox { Tag: uint appId }) return;

        var existing = vm.Config.Games.FirstOrDefault(g => g.AppId == appId);
        if (existing is not null)
        {
            vm.Config.Games.Remove(existing);
        }
        else
        {
            int maxSlots = ReconnectPolicy.GetMaxGameSlots(vm.IsLocal ? null : vm.Config.CustomGameTitle);
            if (vm.Config.Games.Count >= maxSlots)
            {
                LogAccountEvent(vm, AccountLogLevel.Warning, Lang.T("games_limit"));
                RefreshGamesList(vm);
                return;
            }
            var name = GameNameHelper.ResolveGameName(appId, _config, vm.Config.Library);
            vm.Config.Games.Add(new GameEntry { AppId = appId, Name = name });
        }

        Storage.Save(_config);
        vm.UpdateSubText();
        RefreshGamesList(vm);
        if (vm.IsLocal && _localWorker.IsRunning)
            _localWorker.Start(vm.Config.Games);
        else if (!vm.IsLocal && _workers.TryGetValue(vm.Username, out var worker))
            worker.UpdateGamesAndStatus();
    }

    private void AddGame_Click(object sender, RoutedEventArgs e)
    {
        if (AccountsList.SelectedItem is not AccountVm vm) return;

        var ids = ReconnectPolicy.ParseBulkAppIds(TxtAppIdInput.Text);
        if (ids.Count == 0) return;

        int maxSlots = ReconnectPolicy.GetMaxGameSlots(vm.IsLocal ? null : vm.Config.CustomGameTitle);
        int added = 0;
        foreach (var appId in ids)
        {
            if (vm.Config.Games.Count >= maxSlots)
            {
                LogAccountEvent(vm, AccountLogLevel.Warning, Lang.T("games_limit"));
                break;
            }
            if (vm.Config.Games.Any(g => g.AppId == appId))
                continue;

            var urlName = GameNameHelper.TryExtractNameFromStoreUrl(TxtAppIdInput.Text, appId);
            var knownName = GameNameHelper.ResolveGameName(appId, _config, vm.Config.Library, urlName);
            vm.Config.Games.Add(new GameEntry { AppId = appId, Name = knownName });
            added++;
        }

        TxtAppIdInput.Clear();
        if (added > 0)
        {
            Storage.Save(_config);
            vm.UpdateSubText();
            RefreshSelectedAccountUi(vm);

            if (vm.IsLocal && _localWorker.IsRunning)
                _localWorker.Start(vm.Config.Games);
            else if (!vm.IsLocal && _workers.TryGetValue(vm.Username, out var worker))
                worker.UpdateGamesAndStatus();
        }
        else
        {
            RefreshGamesList(vm);
        }
    }

    private void RemoveAccount_Click(object sender, RoutedEventArgs e)
    {
        if (AccountsList.SelectedItem is not AccountVm vm || vm.IsLocal) return;
        RequestConfirm(string.Format(Lang.T("confirm_delete_msg"), vm.DisplayName), () =>
        {
            DetachWorker(vm.Username);
            CancelAutoStop(vm.Username);
            if (string.Equals(_lastErrorAccount, vm.Username, StringComparison.OrdinalIgnoreCase))
            {
                _lastErrorAccount = null;
                BtnQuickReconnect.Visibility = Visibility.Collapsed;
            }
            if (string.Equals(_config.LastSelectedAccount, vm.Username, StringComparison.OrdinalIgnoreCase))
                _config.LastSelectedAccount = string.Empty;
            _config.Accounts.Remove(vm.Config);
            _accounts.Remove(vm);
            ReindexAccounts();
            Storage.Save(_config);
            RefreshWorkspaceVisibility();
            UpdateTrayAndPowerState();
        });
    }

    // --- Add Account Overlay (QR & Credentials) ---

    private void OpenAddAccount_Click(object sender, RoutedEventArgs e)
    {
        TxtAuthStatus.Text = string.Empty;
        GuardCodePanel.Visibility = Visibility.Collapsed;
        TxtLoginUser.Clear();
        TxtLoginPass.Clear();
        TxtLoginPassPlain.Clear();
        TxtGuardCode.Clear();
        _isPasswordVisible = false;
        TxtLoginPass.Visibility = Visibility.Visible;
        TxtLoginPassPlain.Visibility = Visibility.Collapsed;
        ShowOverlay(AddAccountOverlay, AddAccountCard);
        SwitchToQrTab_Click(sender, e);
    }

    private CancellationTokenSource ResetAuthCts()
    {
        CancelAndDisposeAuthCts();
        var cts = new CancellationTokenSource();
        _authCts = cts;
        return cts;
    }

    private void CancelAndDisposeAuthCts()
    {
        var old = _authCts;
        _authCts = null;
        if (old is not null)
        {
            try { old.Cancel(); } catch { }
            old.Dispose();
        }
        _guardCodeTcs?.TrySetCanceled();
        _guardCodeTcs = null;
    }

    private void CloseAddAccount_Click(object sender, RoutedEventArgs e)
    {
        CancelAndDisposeAuthCts();
        QrImage.Source = null;
        HideOverlay(AddAccountOverlay);
    }

    private async void SwitchToQrTab_Click(object sender, RoutedEventArgs e)
    {
        BtnTabQr.Style = (Style)FindResource("AccentButton");
        BtnTabCreds.Style = (Style)FindResource("MatteButton");
        QrPanel.Visibility = Visibility.Visible;
        CredsPanel.Visibility = Visibility.Collapsed;
        TxtAuthStatus.Text = string.Empty;

        var cts = ResetAuthCts();
        var ct = cts.Token;

        try
        {
            var (username, refreshToken) = await SteamWorker.AuthenticateWithQrAsync(url =>
            {
                if (!ct.IsCancellationRequested && ReferenceEquals(_authCts, cts))
                    Dispatcher.InvokeAsync(() => RenderQrCode(url));
            }, ct);

            if (!ReferenceEquals(_authCts, cts)) return;
            SaveAuthenticatedAccount(username, refreshToken);
            HideOverlay(AddAccountOverlay);
        }
        catch (OperationCanceledException) { /* user switched tab or closed */ }
        catch (Exception ex)
        {
            if (ReferenceEquals(_authCts, cts))
                TxtAuthStatus.Text = ex.Message;
        }
    }

    private void SwitchToCredsTab_Click(object sender, RoutedEventArgs e)
    {
        CancelAndDisposeAuthCts();
        QrImage.Source = null;
        BtnTabQr.Style = (Style)FindResource("MatteButton");
        BtnTabCreds.Style = (Style)FindResource("AccentButton");
        QrPanel.Visibility = Visibility.Collapsed;
        CredsPanel.Visibility = Visibility.Visible;
        TxtAuthStatus.Text = string.Empty;
    }

    private static BitmapImage CreateQrBitmap(string payload)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(payload, QRCodeGenerator.ECCLevel.Q);
        var png = new PngByteQRCode(data);
        var bytes = png.GetGraphic(8);

        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = new MemoryStream(bytes);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private void RenderQrCode(string url) => QrImage.Source = CreateQrBitmap(url);

    private async void SignInCreds_Click(object sender, RoutedEventArgs e)
    {
        var user = TxtLoginUser.Text.Trim();
        var pass = _isPasswordVisible ? TxtLoginPassPlain.Text : TxtLoginPass.Password;
        if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(pass)) return;

        BtnDoLogin.IsEnabled = false;
        TxtAuthStatus.Text = Lang.T("status_connecting");

        var cts = ResetAuthCts();
        var ct = cts.Token;

        try
        {
            var auth = new UiAuthenticator(this, ct);
            var (actualUser, token) = await SteamWorker.AuthenticateWithCredentialsAsync(user, pass, auth, ct);
            if (!ReferenceEquals(_authCts, cts)) return;
            SaveAuthenticatedAccount(actualUser, token);
            TxtLoginPass.Clear();
            TxtLoginPassPlain.Clear();
            HideOverlay(AddAccountOverlay);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(_authCts, cts))
                TxtAuthStatus.Text = ex.Message;
        }
        finally
        {
            BtnDoLogin.IsEnabled = true;
            GuardCodePanel.Visibility = Visibility.Collapsed;
        }
    }

    private void TxtLoginPass_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter && BtnDoLogin.IsEnabled)
            SignInCreds_Click(sender, e);
    }

    private void TxtGuardCode_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            SubmitGuardCode_Click(sender, e);
    }

    private void SubmitGuardCode_Click(object sender, RoutedEventArgs e)
    {
        var code = TxtGuardCode.Text.Trim();
        if (string.IsNullOrEmpty(code)) return;
        TxtGuardCode.Clear();
        GuardCodePanel.Visibility = Visibility.Collapsed;
        _guardCodeTcs?.TrySetResult(code);
    }

    internal async Task<string> RequestGuardCodeAsync(CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _guardCodeTcs = tcs;
        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));

        await Dispatcher.InvokeAsync(() =>
        {
            GuardCodePanel.Visibility = Visibility.Visible;
            TxtGuardCode.Focus();
        });
        return await tcs.Task;
    }

    internal void ShowPhoneConfirmHint()
    {
        Dispatcher.InvokeAsync(() => TxtAuthStatus.Text = Lang.T("confirm_phone"));
    }

    private void SaveAuthenticatedAccount(string username, string refreshToken)
    {
        var existing = _config.Accounts.FirstOrDefault(a => a.Username.Equals(username, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            DetachWorker(existing.Username);
            existing.EncryptedRefreshToken = Storage.ProtectToken(refreshToken);
            AttachWorker(existing);
            if (_accounts.FirstOrDefault(a => a.Username.Equals(username, StringComparison.OrdinalIgnoreCase)) is { } vm)
            {
                vm.State = WorkerState.Idle;
                if (AccountsList.SelectedItem == vm)
                    RefreshSelectedAccountUi(vm);
            }
        }
        else
        {
            var acc = new AccountConfig
            {
                Username = username,
                EncryptedRefreshToken = Storage.ProtectToken(refreshToken)
            };
            _config.Accounts.Add(acc);
            var vm = new AccountVm(acc) { DisplayIndex = _accounts.Count(a => !a.IsLocal) + 1, StreamerMode = _config.StreamerMode };
            _accounts.Add(vm);
            AttachWorker(acc);
            AccountsList.SelectedItem = vm;
        }

        if (string.Equals(_lastErrorAccount, username, StringComparison.OrdinalIgnoreCase))
        {
            _lastErrorAccount = null;
            BtnQuickReconnect.Visibility = Visibility.Collapsed;
        }

        Storage.Save(_config);
        RefreshWorkspaceVisibility();
    }

    // --- Spinner & Overlays ---

    private void UpdateConnectingSpinner(bool active)
    {
        if (active && _spinnerRunning) return;
        if (!active && !_spinnerRunning) return;

        _spinnerRunning = active;
        if (active)
        {
            ConnectingSpinner.Visibility = Visibility.Visible;
            if (!SystemParameters.ClientAreaAnimation) return;
            var spin = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            ConnectingSpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, spin);
        }
        else
        {
            ConnectingSpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            ConnectingSpinner.Visibility = Visibility.Collapsed;
        }
    }

    private int NextOverlayToken(Grid overlay)
    {
        var next = _overlayAnimTokens.GetValueOrDefault(overlay) + 1;
        _overlayAnimTokens[overlay] = next;
        return next;
    }

    private void ShowOverlay(Grid overlay, FrameworkElement card)
    {
        _ = NextOverlayToken(overlay);
        overlay.BeginAnimation(OpacityProperty, null);
        if (card.RenderTransform is TranslateTransform tf)
            tf.BeginAnimation(TranslateTransform.YProperty, null);

        overlay.IsHitTestVisible = true;

        if (!SystemParameters.ClientAreaAnimation)
        {
            overlay.Opacity = 1;
            overlay.Visibility = Visibility.Visible;
            if (card.RenderTransform is TranslateTransform t) t.Y = 0;
            return;
        }

        overlay.Opacity = 0;
        overlay.Visibility = Visibility.Visible;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
        overlay.BeginAnimation(OpacityProperty, fade);

        if (card.RenderTransform is TranslateTransform translate)
        {
            var slide = new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
            translate.BeginAnimation(TranslateTransform.YProperty, slide);
        }
    }

    private void HideOverlay(Grid overlay)
    {
        var token = NextOverlayToken(overlay);
        overlay.BeginAnimation(OpacityProperty, null);
        overlay.IsHitTestVisible = false;

        if (!SystemParameters.ClientAreaAnimation || overlay.Visibility != Visibility.Visible)
        {
            overlay.Visibility = Visibility.Collapsed;
            return;
        }

        var fade = new DoubleAnimation(overlay.Opacity, 0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        fade.Completed += (_, _) =>
        {
            if (_overlayAnimTokens.GetValueOrDefault(overlay) == token)
            {
                overlay.BeginAnimation(OpacityProperty, null);
                overlay.Visibility = Visibility.Collapsed;
            }
        };
        overlay.BeginAnimation(OpacityProperty, fade);
    }

    private void OpenFaq_Click(object sender, RoutedEventArgs e) => ShowOverlay(FaqOverlay, FaqCard);
    private void CloseFaq_Click(object sender, RoutedEventArgs e) => HideOverlay(FaqOverlay);
    private void OpenAbout_Click(object sender, RoutedEventArgs e)
    {
        RefreshAboutUpdateUi();
        ShowOverlay(AboutOverlay, AboutCard);
    }

    private void CloseAbout_Click(object sender, RoutedEventArgs e) => HideOverlay(AboutOverlay);

    private static Version GetCurrentAppVersion()
    {
        var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        return v is not null ? UpdateService.NormalizeVersion(v) : new Version(1, 0, 0, 0);
    }

    private string GetEmbeddedChangelogMarkdown()
    {
        if (_embeddedChangelogMarkdown is not null)
            return _embeddedChangelogMarkdown;

        try
        {
            var asm = System.Reflection.Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream("HourDeck.CHANGELOG.md");
            if (stream is not null)
            {
                using var reader = new StreamReader(stream);
                _embeddedChangelogMarkdown = reader.ReadToEnd();
                return _embeddedChangelogMarkdown;
            }
        }
        catch { }

        _embeddedChangelogMarkdown = string.Empty;
        return _embeddedChangelogMarkdown;
    }

    private void RefreshAboutUpdateUi()
    {
        var currentVer = GetCurrentAppVersion();
        var currentStr = UpdateService.FormatVersion(currentVer);

        if (_availableUpdate is not null)
        {
            var newStr = UpdateService.FormatVersion(_availableUpdate.Version);
            AboutUpdateDot.Visibility = Visibility.Visible;
            BtnAbout.ToolTip = string.Format(Lang.T("update_badge_tip"), newStr);
            AboutUpdateBadge.Visibility = Visibility.Visible;
            TxtAboutUpdateBadge.Text = string.Format(Lang.T("update_badge"), newStr);
            TxtUpdateStatus.Text = string.Format(Lang.T("update_available"), newStr);
            TxtUpdateStatus.Foreground = UpdateBlueBrush;
            BtnDownloadUpdate.Visibility = _isCheckingOrUpdating ? Visibility.Collapsed : Visibility.Visible;

            TxtChangelogTitle.Text = string.Format(Lang.T("about_whats_new"), newStr);
            TxtChangelogBody.Text = string.IsNullOrWhiteSpace(_availableUpdate.ReleaseNotes)
                ? Lang.T("update_no_notes")
                : FormatReleaseNotes(_availableUpdate.ReleaseNotes);
        }
        else
        {
            AboutUpdateDot.Visibility = Visibility.Collapsed;
            BtnAbout.ToolTip = null;
            AboutUpdateBadge.Visibility = Visibility.Collapsed;
            BtnDownloadUpdate.Visibility = Visibility.Collapsed;
            TxtUpdateStatus.Foreground = UpdateMutedBrush;

            TxtUpdateStatus.Text = _lastUpdateStatus switch
            {
                UpdateCheckStatus.UpToDate => Lang.T("update_up_to_date"),
                UpdateCheckStatus.NoReleases => Lang.T("update_none_yet"),
                UpdateCheckStatus.Error => Lang.T("update_error"),
                _ => Lang.T("update_up_to_date")
            };

            TxtChangelogTitle.Text = string.Format(Lang.T("about_whats_new"), currentStr);
            var notes = UpdateService.ExtractChangelogForVersion(GetEmbeddedChangelogMarkdown(), currentVer);
            TxtChangelogBody.Text = string.IsNullOrWhiteSpace(notes)
                ? Lang.T("update_no_notes")
                : notes;
        }
    }

    private async Task CheckForUpdatesOnStartupAsync()
    {
        try
        {
            _updateCts?.Cancel();
            _updateCts?.Dispose();
            _updateCts = new CancellationTokenSource();
            var ct = _updateCts.Token;

            await Task.Delay(3500, ct);
            if (_reallyClosing || ct.IsCancellationRequested) return;

            var result = await UpdateService.CheckForUpdatesAsync(GetCurrentAppVersion(), ct);
            if (_reallyClosing || ct.IsCancellationRequested) return;

            await Dispatcher.InvokeAsync(() =>
            {
                if (_reallyClosing) return;
                _lastUpdateStatus = result.Status;
                _availableUpdate = result.Status == UpdateCheckStatus.UpdateAvailable ? result.Release : null;
                RefreshAboutUpdateUi();
            });

            if (result.Status == UpdateCheckStatus.UpdateAvailable && result.Release is not null && _config.AutoInstallUpdates)
            {
                await Dispatcher.InvokeAsync(() => _ = DownloadAndInstallUpdateAsync());
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_isCheckingOrUpdating) return;
        _isCheckingOrUpdating = true;
        BtnCheckUpdates.IsEnabled = false;
        BtnDownloadUpdate.IsEnabled = false;
        TxtUpdateStatus.Text = Lang.T("update_checking");
        TxtUpdateStatus.Foreground = UpdateMutedBrush;

        try
        {
            _updateCts?.Cancel();
            _updateCts?.Dispose();
            _updateCts = new CancellationTokenSource();
            var ct = _updateCts.Token;

            var result = await UpdateService.CheckForUpdatesAsync(GetCurrentAppVersion(), ct);
            if (_reallyClosing) return;

            _lastUpdateStatus = result.Status;
            _availableUpdate = result.Status == UpdateCheckStatus.UpdateAvailable ? result.Release : null;
        }
        catch (OperationCanceledException) { }
        catch
        {
            _lastUpdateStatus = UpdateCheckStatus.Error;
        }
        finally
        {
            _isCheckingOrUpdating = false;
            if (!_reallyClosing)
            {
                BtnCheckUpdates.IsEnabled = true;
                BtnDownloadUpdate.IsEnabled = true;
                RefreshAboutUpdateUi();
            }
        }
    }

    private void ChkAutoUpdate_Click(object sender, RoutedEventArgs e)
    {
        _config.AutoInstallUpdates = ChkAutoUpdate.IsChecked == true;
        Storage.Save(_config);
    }

    private async void DownloadUpdate_Click(object sender, RoutedEventArgs e)
        => await DownloadAndInstallUpdateAsync();

    private async Task DownloadAndInstallUpdateAsync()
    {
        if (_isCheckingOrUpdating || _availableUpdate is null || _reallyClosing) return;

        var release = _availableUpdate;
        var isInstalled = UpdateService.IsInstalledBuild();
        var downloadUrl = isInstalled ? release.InstallerUrl : release.PortableZipUrl;
        var shaUrl = isInstalled ? release.InstallerSha256Url : release.PortableZipSha256Url;
        var fileName = isInstalled ? "HourDeck-Setup.exe" : "HourDeck-win-x64.zip";

        if (string.IsNullOrWhiteSpace(downloadUrl))
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(release.HtmlUrl) { UseShellExecute = true });
            }
            catch { }
            return;
        }

        _isCheckingOrUpdating = true;
        BtnCheckUpdates.IsEnabled = false;
        BtnDownloadUpdate.Visibility = Visibility.Collapsed;
        UpdateProgressPanel.Visibility = Visibility.Visible;
        UpdateProgressBar.Value = 0;
        TxtUpdateProgress.Text = string.Format(Lang.T("update_downloading"), 0);

        try
        {
            _updateCts?.Cancel();
            _updateCts?.Dispose();
            _updateCts = new CancellationTokenSource();
            var ct = _updateCts.Token;

            var tempDir = Path.Combine(Path.GetTempPath(), "HourDeckUpdate");
            var destPath = Path.Combine(tempDir, fileName);

            var progress = new Progress<double>(pct =>
            {
                if (_reallyClosing) return;
                UpdateProgressBar.Value = pct;
                TxtUpdateProgress.Text = string.Format(Lang.T("update_downloading"), (int)Math.Round(pct));
            });

            await UpdateService.DownloadAndVerifyAsync(downloadUrl, shaUrl, fileName, destPath, progress, ct);
            if (_reallyClosing) return;

            TxtUpdateProgress.Text = Lang.T("update_installing");
            UpdateProgressBar.Value = 100;

            if (isInstalled)
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = destPath,
                    Arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH",
                    UseShellExecute = true
                });
            }
            else
            {
                var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "HourDeck.exe");
                var scriptPath = UpdateService.PreparePortableUpdateScript(
                    destPath,
                    AppContext.BaseDirectory,
                    exePath,
                    Environment.ProcessId);

                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c \"{scriptPath}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
            }

            ShutdownCleanly();
            System.Windows.Application.Current.Shutdown();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_reallyClosing)
            {
                UpdateProgressPanel.Visibility = Visibility.Collapsed;
                TxtUpdateStatus.Text = string.Format(Lang.T("update_failed"), ex.Message);
                TxtUpdateStatus.Foreground = UpdateErrorBrush;
                BtnDownloadUpdate.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _isCheckingOrUpdating = false;
            if (!_reallyClosing)
                BtnCheckUpdates.IsEnabled = true;
        }
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        if (AccountsList.SelectedItem is not AccountVm vm) return;
        TxtLogsAccount.Text = vm.DisplayName;
        LogsList.ItemsSource = vm.Logs;
        TxtLogsEmpty.Visibility = vm.Logs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowOverlay(LogsOverlay, LogsCard);
    }

    private void CloseLogs_Click(object sender, RoutedEventArgs e) => HideOverlay(LogsOverlay);

    private void ClearLogs_Click(object sender, RoutedEventArgs e)
    {
        if (AccountsList.SelectedItem is not AccountVm vm) return;
        vm.ClearLogs();
        TxtLogsEmpty.Visibility = Visibility.Visible;
        UpdateBottomStatusBar();
    }

    private void UpdateBottomStatusBar()
    {
        if (AccountsList.SelectedItem is AccountVm selected)
            TxtBottomStatus.Text = selected.GetBottomSummary();
        else
            TxtBottomStatus.Text = Lang.T("status_ready");
    }

    private void LogAccountEvent(AccountVm? vm, AccountLogLevel level, string message, bool updateBottomIfSelected = true)
    {
        if (vm is null || string.IsNullOrWhiteSpace(message)) return;
        vm.AddLog(level, message);
        if (updateBottomIfSelected && AccountsList.SelectedItem == vm)
            UpdateBottomStatusBar();
        if (LogsOverlay.Visibility == Visibility.Visible && AccountsList.SelectedItem == vm)
            TxtLogsEmpty.Visibility = vm.Logs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void StartSingleInstanceListener()
    {
        try
        {
            _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, App.ActivateEventName);
            _ = Task.Run(() =>
            {
                while (!_reallyClosing && _activateEvent is not null)
                {
                    try
                    {
                        if (_activateEvent.WaitOne(1000))
                            RestoreFromTray();
                    }
                    catch { break; }
                }
            });
        }
        catch { /* non-fatal */ }
    }

    private void RestoreWindowPosition()
    {
        if (_config.WindowLeft is not { } l || _config.WindowTop is not { } t)
            return;

        var area = SystemParameters.WorkArea;
        if (l >= area.Left - 50 && l + Width <= area.Right + 50 &&
            t >= area.Top - 50 && t + Height <= area.Bottom + 50)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = l;
            Top = t;
        }
    }

    private void UpdateTrayAndPowerState()
    {
        if (_reallyClosing) return;
        int runningAccounts = _accounts.Count(a => a.State == WorkerState.Running);
        int runningGames = _accounts.Where(a => a.State == WorkerState.Running).Sum(a => a.Config.Games.Count);

        SystemHelpers.SetPreventSleep(_config.PreventSleepWhileIdling && runningAccounts > 0);

        var summary = runningAccounts > 0
            ? $"HourDeck: {runningAccounts} acc • {runningGames} games"
            : "HourDeck";
        _trayIcon.Text = summary.Length > 63 ? summary[..63] : summary;
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (!e.IsAvailable || _reallyClosing) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (_reallyClosing) return;
            foreach (var acc in _config.Accounts.Where(a => a.WasRunning))
            {
                if (_workers.TryGetValue(acc.Username, out var w) && w.State == WorkerState.Reconnecting)
                    w.Start();
            }
        });
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume || _reallyClosing) return;
        Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(3000);
            if (_reallyClosing) return;
            foreach (var acc in _config.Accounts.Where(a => a.WasRunning))
            {
                if (_reallyClosing) return;
                if (_workers.TryGetValue(acc.Username, out var w))
                {
                    await w.StopAsync();
                    w.Start();
                }
            }
        });
    }

    private void ReindexAccounts()
    {
        int i = 1;
        foreach (var vm in _accounts.Where(a => !a.IsLocal))
            vm.DisplayIndex = i++;
    }

    private void ApplyStreamerMode()
    {
        foreach (var vm in _accounts)
        {
            vm.StreamerMode = _config.StreamerMode;
            vm.RefreshDisplayName();
        }
        BtnStreamerMode.Opacity = _config.StreamerMode ? 1.0 : 0.6;
        if (AccountsList.SelectedItem is AccountVm sel)
            TxtSelectedUser.Text = sel.DisplayName;
    }

    private void ToggleStreamerMode_Click(object sender, RoutedEventArgs e)
    {
        _config.StreamerMode = !_config.StreamerMode;
        Storage.Save(_config);
        ApplyStreamerMode();
    }

    private void ChkPreventSleep_Click(object sender, RoutedEventArgs e)
    {
        _config.PreventSleepWhileIdling = ChkPreventSleep.IsChecked == true;
        Storage.Save(_config);
        UpdateTrayAndPowerState();
    }

    private void CopySingleAppId_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: uint appId })
        {
            try
            {
                System.Windows.Clipboard.SetText(appId.ToString());
                if (AccountsList.SelectedItem is AccountVm sel)
                    LogAccountEvent(sel, AccountLogLevel.Info, string.Format(Lang.T("copied_id"), appId));
            }
            catch { /* clipboard busy */ }
        }
    }

    private void CopyAllAppIds_Click(object sender, RoutedEventArgs e)
    {
        if (AccountsList.SelectedItem is not AccountVm vm || vm.Config.Games.Count == 0) return;
        var all = string.Join(", ", vm.Config.Games.Select(g => g.AppId));
        try
        {
            System.Windows.Clipboard.SetText(all);
            LogAccountEvent(vm, AccountLogLevel.Info, string.Format(Lang.T("copied_all_ids"), vm.Config.Games.Count));
        }
        catch { /* clipboard busy */ }
    }

    private void TogglePasswordPeek_Click(object sender, RoutedEventArgs e)
    {
        _isPasswordVisible = !_isPasswordVisible;
        if (_isPasswordVisible)
        {
            TxtLoginPassPlain.Text = TxtLoginPass.Password;
            TxtLoginPass.Visibility = Visibility.Collapsed;
            TxtLoginPassPlain.Visibility = Visibility.Visible;
        }
        else
        {
            TxtLoginPass.Password = TxtLoginPassPlain.Text;
            TxtLoginPassPlain.Visibility = Visibility.Collapsed;
            TxtLoginPass.Visibility = Visibility.Visible;
        }
    }

    private void AccountsList_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep)
        {
            while (dep is not null and not ListBoxItem)
                dep = VisualTreeHelper.GetParent(dep);
            if (dep is ListBoxItem item)
                item.IsSelected = true;
            else
                return;
        }
        if (AccountsList.SelectedItem is not AccountVm vm) return;
        var menu = new System.Windows.Controls.ContextMenu
        {
            Background = MenuBgBrush,
            BorderBrush = MenuBorderBrush,
            BorderThickness = new Thickness(1)
        };

        var toggleItem = new System.Windows.Controls.MenuItem
        {
            Header = vm.State is WorkerState.Running or WorkerState.Connecting or WorkerState.Reconnecting
                ? Lang.T("pause")
                : Lang.T("start"),
            Foreground = MenuTextBrush
        };
        toggleItem.Click += (_, _) => ToggleStartPause_Click(sender, e);
        menu.Items.Add(toggleItem);

        if (!vm.IsLocal)
        {
            var reloginItem = new System.Windows.Controls.MenuItem { Header = Lang.T("relogin_btn"), Foreground = MenuTextBrush };
            reloginItem.Click += (_, _) => OpenAddAccount_Click(sender, e);
            menu.Items.Add(reloginItem);

            var delItem = new System.Windows.Controls.MenuItem { Header = Lang.T("remove_account"), Foreground = MenuTextBrush };
            delItem.Click += (_, _) => RemoveAccount_Click(sender, e);
            menu.Items.Add(delItem);
        }

        menu.IsOpen = true;
    }

    private void RequestConfirm(string message, Action onConfirm)
    {
        LblConfirmMsg.Text = message;
        _pendingConfirmAction = onConfirm;
        ShowOverlay(ConfirmOverlay, ConfirmCard);
        BtnConfirmOk.Focus();
    }

    private void CancelConfirm_Click(object sender, RoutedEventArgs e)
    {
        _pendingConfirmAction = null;
        HideOverlay(ConfirmOverlay);
    }

    private void AcceptConfirm_Click(object sender, RoutedEventArgs e)
    {
        var act = _pendingConfirmAction;
        _pendingConfirmAction = null;
        HideOverlay(ConfirmOverlay);
        act?.Invoke();
    }

    private sealed class UiAuthenticator(MainWindow window, CancellationToken ct) : IAuthenticator
    {
        public Task<string> GetDeviceCodeAsync(bool previousCodeWasIncorrect) => window.RequestGuardCodeAsync(ct);
        public Task<string> GetEmailCodeAsync(string email, bool previousCodeWasIncorrect) => window.RequestGuardCodeAsync(ct);
        public Task<bool> AcceptDeviceConfirmationAsync()
        {
            window.ShowPhoneConfirmHint();
            return Task.FromResult(true);
        }
    }

    private static string FormatReleaseNotes(string raw)
    {
        var lines = raw.Replace("\r\n", "\n").Split('\n');
        var sb = new System.Text.StringBuilder();
        foreach (var line in lines)
        {
            var s = line.Trim();
            if (s.StartsWith("### ")) s = s.Substring(4);
            else if (s.StartsWith("## ")) s = s.Substring(3);
            else if (s.StartsWith("# ")) s = s.Substring(2);
            else if (s.StartsWith("- ")) s = "• " + s.Substring(2);
            s = s.Replace("`", "").Replace("**", "");
            sb.AppendLine(s);
        }
        return sb.ToString().Trim();
    }

    private static string FormatPlaytime(int minutes, double targetHours = 0)
    {
        bool isRu = Lang.Current == "ru";
        if (targetHours > 0)
        {
            double hrs = minutes / 60.0;
            return isRu ? $"{hrs:0.0} / {targetHours:0.#} ч" : $"{hrs:0.0} / {targetHours:0.#} h";
        }
        if (minutes <= 0)
            return string.Empty;
        if (minutes < 60)
            return isRu ? $"{minutes} м" : $"{minutes} m";
        double hours = minutes / 60.0;
        return isRu ? $"{hours:0.0} ч" : $"{hours:0.0} h";
    }

    private void AutoStopHelp_Click(object sender, RoutedEventArgs e)
    {
        AutoStopHelpPopup.IsOpen = !AutoStopHelpPopup.IsOpen;
    }
}
