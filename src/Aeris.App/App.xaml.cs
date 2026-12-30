using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Aeris.App.DesignSystem;
using Aeris.App.Localization;
using Aeris.App.Views;
using Aeris.Core.Models;
using Aeris.Core.Services;
using Aeris.Windows.Services;
using Microsoft.Win32;

namespace Aeris.App;

public partial class App : Application
{
    private const int WM_POWERBROADCAST = 0x0218;
    private const int PBT_APMSUSPEND = 0x0004;
    private const int PBT_APMRESUMEAUTOMATIC = 0x0012;
    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private uint _showInstanceMessage;

    private AirPodsManager? _manager;
    private TrayIconManager? _tray;
    private GlobalHotkeyService? _hotkeys;
    private MainWindow? _mainWindow;
    private ConnectionPopupWindow? _popupWindow;
    private TrayMenuWindow? _trayMenuWindow;
    private WelcomeWindow? _welcomeWindow;
    private HwndSource? _hwndSource;
    private Mutex? _singleInstanceMutex;
    private string? _explicitFramesDir;
    private bool _launchedFromSetup;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool isGlassDebug = e.Args.Any(a => string.Equals(a, "--glass-debug", StringComparison.OrdinalIgnoreCase));
        if (isGlassDebug)
        {
            int capIdx = Array.FindIndex(e.Args, a => string.Equals(a, "--capture-proof", StringComparison.OrdinalIgnoreCase));
            if (capIdx >= 0 && capIdx + 1 < e.Args.Length)
            {
                string outDir = e.Args[capIdx + 1];
                string report = GlassDebugWindow.RunAutomatedVerificationSuite(outDir);
                System.IO.File.WriteAllText(System.IO.Path.Combine(outDir, "verification_report.txt"), report);
                Shutdown(0);
                return;
            }

            ShutdownMode = ShutdownMode.OnLastWindowClose;
            var debugWin = new GlassDebugWindow();
            debugWin.Show();
            debugWin.Activate();
            return;
        }

        int docsIdx = Array.FindIndex(e.Args, a => string.Equals(a, "--export-docs-images", StringComparison.OrdinalIgnoreCase));
        if (docsIdx >= 0 && docsIdx + 1 < e.Args.Length)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            DocsShowcaseExporter.ExportAll(e.Args[docsIdx + 1]);
            Shutdown(0);
            return;
        }

        int vidIdx = Array.FindIndex(e.Args, a => string.Equals(a, "--export-docs-video", StringComparison.OrdinalIgnoreCase));
        if (vidIdx >= 0 && vidIdx + 1 < e.Args.Length)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            DocsShowcaseExporter.ExportVideoFrames(e.Args[vidIdx + 1]);
            Shutdown(0);
            return;
        }

        bool isDemo = e.Args.Any(a => string.Equals(a, "--demo", StringComparison.OrdinalIgnoreCase));
        bool startMinimizedArg = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        bool forceWelcomeArg = e.Args.Any(a =>
            string.Equals(a, "--welcome", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "--onboarding", StringComparison.OrdinalIgnoreCase));
        _launchedFromSetup = e.Args.Any(a => string.Equals(a, "--from-setup", StringComparison.OrdinalIgnoreCase));
        int framesIdx = Array.FindIndex(e.Args, a => string.Equals(a, "--frames-dir", StringComparison.OrdinalIgnoreCase));
        if (framesIdx >= 0 && framesIdx + 1 < e.Args.Length)
            _explicitFramesDir = e.Args[framesIdx + 1];

        _showInstanceMessage = RegisterWindowMessageW(isDemo ? "Aeris.ShowExistingDemo" : "Aeris.ShowExistingInstance");

        // Use Local\ mutex and guard against UnauthorizedAccessException when another instance runs elevated
        string mutexName = isDemo ? "Local\\AerisDemoInstance_v2" : "Local\\AerisSingleInstance_v2";
        bool isNew;
        try
        {
            _singleInstanceMutex = new Mutex(true, mutexName, out isNew);
        }
        catch (UnauthorizedAccessException)
        {
            isNew = false;
        }
        if (!isNew)
        {
            // Bring the already-running Aeris window to the foreground instead of silently exiting!
            if (_showInstanceMessage != 0)
                PostMessageW(HWND_BROADCAST, _showInstanceMessage, IntPtr.Zero, IntPtr.Zero);
            Shutdown();
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _manager = new AirPodsManager(isDemoMode: isDemo);
        Loc.Current.Language = _manager.Settings.Language;
        ThemeService.Apply(
            _manager.Settings.Theme,
            _manager.Settings.EnableTransparency,
            _manager.Settings.GlassOpacity,
            _manager.Settings.BackgroundTintHex,
            _manager.Settings.AccentColorHex,
            _manager.Settings.BackgroundStyle,
            _manager.Settings.GlassLook);

        _tray = new TrayIconManager();
        _hotkeys = new GlobalHotkeyService();

        _popupWindow = new ConnectionPopupWindow
        {
            ExplicitFramesDir = _explicitFramesDir
        };
        _popupWindow.OpenMainRequested += (_, _) => _mainWindow?.ShowFromTrayAnimated();
        _popupWindow.ConnectToPcRequested += async (_, _) => await HandleConnectFromOtherDeviceToastAsync();
        _popupWindow.OtherDeviceDismissed += (_, _) => _manager?.SnoozeOtherDeviceNotification(TimeSpan.FromMinutes(10));

        _trayMenuWindow = new TrayMenuWindow();
        _trayMenuWindow.OpenMainRequested += (_, _) => _mainWindow?.ShowFromTrayAnimated();
        _trayMenuWindow.ModeSelected += async (_, mode) => await _manager.SetListeningModeAsync(mode);
        _trayMenuWindow.PairSelected += async (_, addr) => await _manager.SelectPairAsync(addr);
        _trayMenuWindow.ConnectToggleRequested += async (_, _) => await _manager.ConnectOrOpenSettingsAsync();
        _trayMenuWindow.StyleRequested += (_, _) => _mainWindow?.OpenStyleDirectly();
        _trayMenuWindow.SettingsRequested += (_, _) => _mainWindow?.OpenSettingsDirectly();
        _trayMenuWindow.ExitRequested += (_, _) => ExitCleanly();

        _mainWindow = new MainWindow(
            _manager,
            () => _tray.GetIconRect(),
            ShowConnectionPopupNow,
            ShowWelcomeWindow,
            RegisterHotkeys);
        _mainWindow.RecreateWindowRequested += OnMainWindowRecreateRequested;

        // Initialize HWND before attaching tray & global hotkeys
        var helper = new WindowInteropHelper(_mainWindow);
        IntPtr hwnd = helper.EnsureHandle();
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);

        _tray.MenuModelProvider = BuildTrayMenuModel;
        _tray.LeftClicked += (_, _) => Dispatcher.Invoke(() =>
        {
            if (_trayMenuWindow?.IsVisible == true) _trayMenuWindow.Hide();
            _mainWindow.ToggleFromTray();
        });
        _tray.RightClicked += (_, _) => Dispatcher.Invoke(() =>
        {
            _trayMenuWindow?.ShowAtCursor(
                BuildTrayMenuModel(),
                _manager.Settings.Theme,
                _manager.Settings.EnableTransparency,
                _manager.Settings.GlassLook,
                _manager.Settings.GlassOpacity);
        });
        _tray.ModeSelected += async (_, mode) => await _manager.SetListeningModeAsync(mode);
        _tray.ConnectToggleRequested += async (_, _) => await _manager.ConnectOrOpenSettingsAsync();
        _tray.SettingsRequested += (_, _) => Dispatcher.Invoke(() => _mainWindow.OpenSettingsDirectly());
        _tray.ExitRequested += (_, _) => Dispatcher.Invoke(ExitCleanly);

        string? initialIcon = _manager.AssetManager.GetTrayIconPath(_manager.CurrentState.ResolvedModel, _manager.CurrentState.IsConnected);
        _tray.Initialize(hwnd, initialIcon, BuildTrayTooltip(_manager.CurrentState));

        _hotkeys.AttachWindow(hwnd);
        RegisterHotkeys();

        _manager.StateChanged += (_, state) => Dispatcher.BeginInvoke(() =>
        {
            UpdateTrayVisuals(state);
            _popupWindow?.UpdateBatteryIfVisible(state);
        });
        _manager.DeviceConnected += (_, state) => Dispatcher.BeginInvoke(() =>
        {
            if (_manager.Settings.ShowConnectionPopup && _manager.Settings.NotifyOnConnect)
                ShowConnectionPopup(state);
            else if (_popupWindow?.IsShowingOtherDevicePrompt == true)
                _popupWindow.Dismiss();
        });
        _manager.ConnectedToOtherDeviceDetected += (_, state) => Dispatcher.BeginInvoke(() =>
        {
            if (_manager.Settings.NotifyOnOtherDevice)
                ShowOtherDevicePopup(state);
        });
        _manager.CaseOpenedDetected += (_, state) => Dispatcher.BeginInvoke(() =>
        {
            if (_manager.Settings.ShowCaseOpenPopup)
                ShowCaseOpenPopup(state);
        });
        _manager.LowBatteryAlert += (_, args) => Dispatcher.BeginInvoke(() =>
        {
            if (_manager.Settings.NotifyOnLowBattery)
                ShowConnectionPopup(args.State);
        });

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        await _manager.StartAsync();

        // First-run animated Liquid Glass Welcome Tour (or forced via --welcome)
        bool shouldShowWelcome = forceWelcomeArg || (!isDemo && !startMinimizedArg && !_manager.Settings.HasCompletedOnboarding);
        if (shouldShowWelcome)
        {
            ShowWelcomeWindow(startFromOpenCase: _launchedFromSetup);
            _launchedFromSetup = false;
            return;
        }

        // Start minimized ONLY when explicitly launched with --minimized (e.g. from Windows Autostart).
        // Double-clicking Aeris.exe or the Start Menu shortcut ALWAYS opens the control window!
        bool shouldStartMinimized = !isDemo && startMinimizedArg;
        if (!shouldStartMinimized)
        {
            _mainWindow.ShowFromTrayAnimated();
        }
    }

    private void OnMainWindowRecreateRequested(object? sender, (bool OpenSettings, bool OpenStyle, double Left, double Top) args)
    {
        if (_manager is null || _tray is null || _hotkeys is null) return;

        var oldWin = _mainWindow;
        if (oldWin is not null)
            oldWin.RecreateWindowRequested -= OnMainWindowRecreateRequested;

        _hwndSource?.RemoveHook(WndProc);
        _tray.Dispose();
        _hotkeys.Dispose();

        var newWin = new MainWindow(
            _manager,
            () => _tray.GetIconRect(),
            ShowConnectionPopupNow,
            ShowWelcomeWindow,
            RegisterHotkeys)
        {
            Left = args.Left,
            Top = args.Top
        };
        newWin.RecreateWindowRequested += OnMainWindowRecreateRequested;
        _mainWindow = newWin;

        IntPtr newHwnd = new WindowInteropHelper(newWin).EnsureHandle();
        _hwndSource = HwndSource.FromHwnd(newHwnd);
        _hwndSource?.AddHook(WndProc);

        _tray = new TrayIconManager { MenuModelProvider = BuildTrayMenuModel };
        _tray.LeftClicked += (_, _) => Dispatcher.Invoke(() =>
        {
            if (_trayMenuWindow?.IsVisible == true) _trayMenuWindow.Hide();
            _mainWindow?.ToggleFromTray();
        });
        _tray.RightClicked += (_, _) => Dispatcher.Invoke(() =>
        {
            _trayMenuWindow?.ShowAtCursor(
                BuildTrayMenuModel(),
                _manager.Settings.Theme,
                _manager.Settings.EnableTransparency,
                _manager.Settings.GlassLook,
                _manager.Settings.GlassOpacity);
        });
        _tray.ModeSelected += async (_, mode) => await _manager.SetListeningModeAsync(mode);
        _tray.ConnectToggleRequested += async (_, _) => await _manager.ConnectOrOpenSettingsAsync();
        _tray.SettingsRequested += (_, _) => Dispatcher.Invoke(() => _mainWindow?.OpenSettingsDirectly());
        _tray.ExitRequested += (_, _) => Dispatcher.Invoke(ExitCleanly);

        string? icon = _manager.AssetManager.GetTrayIconPath(_manager.CurrentState.ResolvedModel, _manager.CurrentState.IsConnected);
        _tray.Initialize(newHwnd, icon, BuildTrayTooltip(_manager.CurrentState));

        _hotkeys = new GlobalHotkeyService();
        _hotkeys.AttachWindow(newHwnd);
        RegisterHotkeys();

        newWin.Show();
        if (args.OpenStyle)
            newWin.SnapNavigationForDocs(showSettings: false, showStyle: true, showEqualizer: false);
        else if (args.OpenSettings)
            newWin.SnapNavigationForDocs(showSettings: true, showStyle: false, showEqualizer: false);
        newWin.Activate();

        if (oldWin is not null)
        {
            oldWin.SetAllowRealClose();
            oldWin.Close();
        }
    }

    private void ShowWelcomeWindow() => ShowWelcomeWindow(startFromOpenCase: false);

    private void ShowWelcomeWindow(bool startFromOpenCase)
    {
        if (_manager is null || _mainWindow is null) return;
        if (_welcomeWindow is { IsVisible: true })
        {
            _welcomeWindow.Activate();
            return;
        }

        _welcomeWindow = new WelcomeWindow(
            _manager,
            async () =>
            {
                _welcomeWindow = null;
                await _manager.RefreshRealDevicesAsync();
                _mainWindow.ApplyCurrentThemeAndBackdrop();
                _mainWindow.ShowFromTrayAnimated();
            },
            startFromOpenCase: startFromOpenCase,
            explicitFramesDir: _explicitFramesDir);
        _welcomeWindow.Show();
        _welcomeWindow.Activate();
    }

    private bool RegisterHotkeys()
    {
        if (_hotkeys is null || _manager is null) return false;
        _hotkeys.UnregisterAll();

        void Feedback()
        {
            if (_manager.Settings.Hotkeys.PlayConfirmationSound)
                GlobalHotkeyService.PlayConfirmationSound();
        }

        bool allOk = true;
        var activeGestures = _manager.Settings.Hotkeys.GetAllActiveGestures();
        foreach (var (action, gesture) in activeGestures)
        {
            if (string.IsNullOrWhiteSpace(gesture)) continue;
            Action? handler = action switch
            {
                HotkeyActionKind.CycleListeningMode => () => { Feedback(); _ = _manager.CycleListeningModeAsync(); },
                HotkeyActionKind.PreviousListeningMode => () => { Feedback(); _ = _manager.PreviousListeningModeAsync(); },
                HotkeyActionKind.ModeOff => () => { Feedback(); _ = _manager.ToggleOrSetListeningModeAsync(ListeningMode.Off); },
                HotkeyActionKind.ModeTransparency => () => { Feedback(); _ = _manager.ToggleOrSetListeningModeAsync(ListeningMode.Transparency); },
                HotkeyActionKind.ModeAdaptive => () => { Feedback(); _ = _manager.ToggleOrSetListeningModeAsync(ListeningMode.Adaptive); },
                HotkeyActionKind.ModeNoiseCancellation => () => { Feedback(); _ = _manager.ToggleOrSetListeningModeAsync(ListeningMode.NoiseCancellation); },
                HotkeyActionKind.HoldTransparency => () =>
                {
                    Feedback();
                    if (_manager.HoldTransparency.IsActive)
                        _ = _manager.ReleaseHoldTransparencyAsync("hotkey-toggle");
                    else
                        _ = _manager.TriggerTimedTransparencyAsync(_manager.Settings.HoldTransparencyQuickSeconds);
                },
                HotkeyActionKind.ToggleConversationAwareness => () => { Feedback(); _ = _manager.ToggleConversationAwarenessAsync(); },
                HotkeyActionKind.ToggleMute => () => { Feedback(); _manager.ToggleMute(); },
                HotkeyActionKind.ToggleConnect => () => { Feedback(); _ = _manager.ConnectOrOpenSettingsAsync(); },
                HotkeyActionKind.ConnectLast => () => { Feedback(); _ = _manager.ConnectOrOpenSettingsAsync(); },
                HotkeyActionKind.DisconnectActive => () =>
                {
                    Feedback();
                    if (!string.IsNullOrWhiteSpace(_manager.CurrentState.BluetoothAddress))
                        _ = _manager.DisconnectPairAsync(_manager.CurrentState.BluetoothAddress);
                },
                HotkeyActionKind.ToggleWindow => () => Dispatcher.BeginInvoke(() => _mainWindow?.ToggleFromTray()),
                _ => null
            };

            if (handler is not null)
            {
                bool ok = _hotkeys.TryRegisterAction(action, gesture, handler, out _);
                if (!ok) allOk = false;
            }
        }
        return allOk;
    }

    private void ShowConnectionPopupNow() => ShowConnectionPopup(_manager!.CurrentState);

    private void ShowConnectionPopup(AirPodsDeviceState state)
    {
        if (_popupWindow is null || _manager is null) return;
        _popupWindow.ShowForDevice(
            state,
            _manager.AssetManager,
            _manager.Settings.Theme,
            _manager.Settings.EnableTransparency,
            _manager.Settings.GlassOpacity,
            _manager.Settings.GlassLook);
    }

    private void ShowCaseOpenPopup(AirPodsDeviceState state)
    {
        if (_popupWindow is null || _manager is null) return;
        _popupWindow.ShowCaseOpened(
            state,
            _manager.AssetManager,
            _manager.Settings.Theme,
            _manager.Settings.EnableTransparency,
            _manager.Settings.GlassOpacity,
            _manager.Settings.GlassLook,
            _manager.Settings.CaseOpenPopupSeconds);
    }

    private void ShowOtherDevicePopup(AirPodsDeviceState state)
    {
        if (_popupWindow is null || _manager is null) return;
        _popupWindow.ShowConnectedToOtherDevice(
            state,
            _manager.AssetManager,
            _manager.Settings.Theme,
            _manager.Settings.EnableTransparency,
            _manager.Settings.GlassOpacity,
            _manager.Settings.GlassLook);
    }

    private async Task HandleConnectFromOtherDeviceToastAsync()
    {
        if (_manager is null || _popupWindow is null) return;
        bool connected = await _manager.ConnectToPcFromToastAsync();
        if (connected)
        {
            if (!_manager.Settings.ShowConnectionPopup || !_manager.Settings.NotifyOnConnect)
                _popupWindow.Dismiss();
        }
        else
        {
            // Give Windows a brief moment for audio endpoint arrival, then cleanly close prompt
            await Task.Delay(2500);
            if (_popupWindow.IsShowingOtherDevicePrompt)
            {
                if (_manager.CurrentState.IsConnected)
                {
                    if (_manager.Settings.ShowConnectionPopup && _manager.Settings.NotifyOnConnect)
                        ShowConnectionPopup(_manager.CurrentState);
                    else
                        _popupWindow.Dismiss();
                }
                else
                {
                    _popupWindow.Dismiss();
                }
            }
        }
    }

    private void UpdateTrayVisuals(AirPodsDeviceState state)
    {
        if (_tray is null || _manager is null) return;
        string? iconPath = _manager.AssetManager.GetTrayIconPath(state.ResolvedModel, state.IsConnected);
        _tray.Update(iconPath, BuildTrayTooltip(state));
    }

    private static string BuildTrayTooltip(AirPodsDeviceState state)
    {
        if (!state.IsConnected)
            return $"{state.FriendlyName} — {Loc.Current.StatusDisconnected}";

        var caps = DeviceCapabilitiesService.GetCapabilities(state.ResolvedModel);
        var b = state.Battery;

        if (caps.IsOverEarSingleBattery && b.SinglePercent.HasValue)
            return $"{state.FriendlyName} • {b.SinglePercent.Value}%";

        var parts = new List<string>(3);
        string lKey = Loc.Current.IsEn ? "L" : "Л";
        string rKey = Loc.Current.IsEn ? "R" : "П";
        string cKey = Loc.Current.IsEn ? "C" : "К";
        if (b.LeftPercent.HasValue) parts.Add($"{lKey}:{b.LeftPercent.Value}%");
        if (b.RightPercent.HasValue) parts.Add($"{rKey}:{b.RightPercent.Value}%");
        if (b.EffectiveCasePercent.HasValue) parts.Add($"{cKey}:{b.EffectiveCasePercent.Value}%");

        return parts.Count > 0
            ? $"{state.FriendlyName} • {string.Join(" ", parts)}"
            : $"{state.FriendlyName} — {Loc.Current.StatusConnected}";
    }

    private TrayMenuModel BuildTrayMenuModel()
    {
        var state = _manager!.CurrentState;
        var caps = DeviceCapabilitiesService.GetCapabilities(state.ResolvedModel);
        bool allowOff = _manager.Settings.AllowOffModeInBar && (state.EffectiveAllowOff ?? true);
        var modes = caps.GetAvailableModes(allowOff);

        return new TrayMenuModel(
            state.FriendlyName,
            BuildTrayTooltip(state).Replace(state.FriendlyName, "").Trim(' ', '•', '—'),
            state.IsConnected,
            modes,
            state.EffectiveListeningMode,
            state.IsAdvancedControlAvailable,
            _manager.Settings.Language,
            state.KnownPairs,
            state.BluetoothAddress);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_showInstanceMessage != 0 && (uint)msg == _showInstanceMessage)
        {
            Dispatcher.BeginInvoke(() => _mainWindow?.ShowFromTrayAnimated());
            handled = true;
            return IntPtr.Zero;
        }
        if (_tray?.HandleWindowMessage(msg, wParam, lParam) == true)
        {
            handled = true;
            return IntPtr.Zero;
        }
        if (_hotkeys?.HandleWindowMessage(msg, wParam) == true)
        {
            handled = true;
            return IntPtr.Zero;
        }
        if (msg == WM_POWERBROADCAST)
        {
            int pbt = wParam.ToInt32();
            if (pbt == PBT_APMSUSPEND)
            {
                _manager?.OnSystemSuspend();
            }
            else if (pbt == PBT_APMRESUMEAUTOMATIC)
            {
                _manager?.OnSystemResume();
            }
        }
        return IntPtr.Zero;
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle)
        {
            Dispatcher.BeginInvoke(() => _mainWindow?.ApplyCurrentThemeAndBackdrop());
        }
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect)
        {
            _manager?.OnWorkstationLocked();
        }
    }

    private void ExitCleanly()
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _hwndSource?.RemoveHook(WndProc);
        _hotkeys?.Dispose();
        _tray?.Dispose();
        _manager?.Dispose();
        _welcomeWindow?.Close();
        _trayMenuWindow?.Close();
        _popupWindow?.Close();
        if (_mainWindow is not null)
        {
            _mainWindow.SetAllowRealClose();
            _mainWindow.Close();
        }
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _hotkeys?.Dispose();
        _tray?.Dispose();
        _manager?.Dispose();
        base.OnExit(e);
    }
}
