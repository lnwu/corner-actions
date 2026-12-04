using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CornerActions;

/// <summary>
/// The tray-only application. Owns the notify icon, the polling timer, the monitor
/// cache and the corner detector; there is no main window.
/// </summary>
internal sealed class TrayAppContext : ApplicationContext
{
    /// <summary>
    /// Cursor polling interval. 50 ms keeps the dwell measurement within one tick
    /// while calling GetCursorPos at a rate that costs nothing measurable.
    /// </summary>
    private const int PollIntervalMs = 50;

    private const int SessionCheckIntervalMs = 250;

    /// <summary>
    /// While the session is locked, presenting, or an exclusive full-screen app is
    /// in front, the feature cannot fire anyway, so the poll slows to 1 Hz. That
    /// keeps a full-screen game from being woken 20 times a second by a tray app.
    /// </summary>
    private const int SuppressedPollIntervalMs = 1000;
    private const int LayoutRetryIntervalMs = 2000;
    private const int CursorErrorLogIntervalMs = 60_000;

    private readonly StartupOptions _options;
    private readonly NotifyIcon _icon;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly MessageWindow _messageWindow;
    private readonly Icon _trayIcon;

    private AppConfig _config;
    private Strings _strings;
    private CornerDetector _detector;
    private WakeGuard _wakeGuard;
    private List<MonitorInfo> _monitors = [];

    private long _lastSessionCheckMs;
    private long _lastLayoutAttemptMs;
    private long _lastCursorErrorLogMs;
    private bool _sessionSuppressed;
    private bool _suppressionLogged;
    private int _lastLoggedX = int.MinValue;
    private int _lastLoggedY = int.MinValue;
    private int _rawMoveAccumPx;
    private int _lastVerifyX;
    private int _lastVerifyY;
    private bool _hasVerifyCursor;
    private volatile bool _layoutDirty;
    private bool _disposed;

    internal TrayAppContext(AppConfig config, StartupOptions options)
    {
        _config = config;
        _options = options;
        _strings = new Strings(config.Language);
        _detector = CreateDetector(config);
        _wakeGuard = new WakeGuard(config.WakeHoldMilliseconds);

        _trayIcon = AppIcon.Load();
        _icon = new NotifyIcon
        {
            Icon = _trayIcon,
        };

        _icon.MouseUp += OnIconMouseUp;
        _icon.DoubleClick += (_, _) => ToggleEnabled();

        _messageWindow = new MessageWindow();
        _messageWindow.TaskbarCreated += OnTaskbarCreated;
        _messageWindow.AlreadyRunning += OnAlreadyRunning;
        _messageWindow.DisplayStatusChanged += OnDisplayStatusChanged;
        _messageWindow.PowerSuspendOrResume += OnPowerSuspendOrResume;
        _messageWindow.IntentionalWakeInput += OnIntentionalWakeInput;
        _messageWindow.RawMouseMoved += OnRawMouseMoved;

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        _timer = new System.Windows.Forms.Timer { Interval = PollIntervalMs };
        _timer.Tick += OnTick;

        RebuildLayout("startup");
        SyncRuntimeState();
        _icon.Visible = true;

        Log.Info(
            $"started enabled={_config.Enabled} scope={_config.Monitors} " +
            $"cornerSizeDips={_config.CornerSizeDips} dwellMs={_config.DwellMilliseconds} " +
            $"wakeHoldMs={_config.WakeHoldMilliseconds} " +
            $"topLeft={_config.TopLeft} topRight={_config.TopRight} " +
            $"mode={(_options.DryRun ? "dry-run" : "live")} lang={_strings.Code} monitors={_monitors.Count}");
    }

    internal IReadOnlyList<MonitorInfo> ActiveMonitors => _monitors;

    internal int TriggerCount { get; private set; }

    protected override void ExitThreadCore()
    {
        if (!_disposed)
        {
            _disposed = true;

            _timer.Stop();
            _timer.Dispose();

            _wakeGuard.Reset();

            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _messageWindow.TaskbarCreated -= OnTaskbarCreated;
            _messageWindow.AlreadyRunning -= OnAlreadyRunning;
            _messageWindow.DisplayStatusChanged -= OnDisplayStatusChanged;
            _messageWindow.PowerSuspendOrResume -= OnPowerSuspendOrResume;
            _messageWindow.IntentionalWakeInput -= OnIntentionalWakeInput;
            _messageWindow.RawMouseMoved -= OnRawMouseMoved;
            _messageWindow.Dispose();

            _icon.Visible = false;
            _icon.Dispose();
            _trayIcon.Dispose();

            Log.Info($"stopped triggers={TriggerCount}");
        }

        base.ExitThreadCore();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = Environment.TickCount64;

        if (now - _lastSessionCheckMs >= SessionCheckIntervalMs)
        {
            _lastSessionCheckMs = now;

            var suppressed = SessionState.ShouldSkipAction();
            if (suppressed != _sessionSuppressed)
            {
                _sessionSuppressed = suppressed;
                if (suppressed && _wakeGuard.State != WakeGuardState.Idle)
                {
                    _wakeGuard.Reset();
                    Log.Info("wake-guard disarmed reason=session-suppressed");
                }

                SyncRuntimeState();
                Log.Info($"session suppressed={suppressed} pollMs={_timer.Interval}");
            }
        }

        if (_wakeGuard.State != WakeGuardState.Idle)
        {
            HandleWakeGuardTick(now);
            return;
        }

        if (_layoutDirty)
        {
            RebuildLayout("display-changed");
        }

        if (_monitors.Count == 0)
        {
            if (now - _lastLayoutAttemptMs >= LayoutRetryIntervalMs)
            {
                RebuildLayout("retry");
            }

            return;
        }

        var mouseDown = SessionState.AnyMouseButtonDown();
        if (_sessionSuppressed || mouseDown)
        {
            if (_options.Verbose && !_suppressionLogged)
            {
                _suppressionLogged = true;
                Log.Info($"suppressed session={_sessionSuppressed} mouseDown={mouseDown}");
            }

            _detector.ResetDwell();
            return;
        }

        _suppressionLogged = false;

        if (!NativeMethods.GetCursorPos(out var cursor))
        {
            // Locked or non-input desktops cannot be queried. Log rarely: this can
            // repeat on every tick for as long as the session stays unavailable.
            if (now - _lastCursorErrorLogMs >= CursorErrorLogIntervalMs)
            {
                _lastCursorErrorLogMs = now;
                Log.Warn($"cursor query failed win32={Marshal.GetLastWin32Error()}");
            }

            return;
        }

        var corner = _detector.Evaluate(
            _monitors,
            _config.TopLeft,
            _config.TopRight,
            cursor.X,
            cursor.Y,
            now);

        if (_options.Verbose && (cursor.X != _lastLoggedX || cursor.Y != _lastLoggedY))
        {
            _lastLoggedX = cursor.X;
            _lastLoggedY = cursor.Y;
            Log.Info($"cursor x={cursor.X} y={cursor.Y} corner={Describe(corner)}");
        }

        if (corner != HotCorner.None)
        {
            Fire(corner);
        }
    }

    private void HandleWakeGuardTick(long now)
    {
        if (_sessionSuppressed)
        {
            _wakeGuard.Reset();
            Log.Info("wake-guard disarmed reason=session-suppressed");
            SyncRuntimeState();
            return;
        }

        var movePx = 0;
        if (_wakeGuard.State == WakeGuardState.Verifying)
        {
            if (SessionState.AnyMouseButtonDown())
            {
                _wakeGuard.OnIntentionalInput();
                Log.Info("wake-guard cancelled reason=mouse-button");
                SyncRuntimeState();
                return;
            }

            if (!NativeMethods.GetCursorPos(out var cursor))
            {
                _wakeGuard.Reset();
                Log.Info("wake-guard disarmed reason=cursor-unavailable");
                SyncRuntimeState();
                return;
            }

            var cursorDelta = _hasVerifyCursor
                ? (int)Math.Min(int.MaxValue, Math.Abs((long)cursor.X - _lastVerifyX) + Math.Abs((long)cursor.Y - _lastVerifyY))
                : 0;
            _lastVerifyX = cursor.X;
            _lastVerifyY = cursor.Y;
            _hasVerifyCursor = true;
            movePx = Math.Max(_rawMoveAccumPx, cursorDelta);
            _rawMoveAccumPx = 0;
        }

        var decision = _wakeGuard.Evaluate(movePx, now);
        switch (decision)
        {
            case WakeDecision.ConfirmWake:
                Log.Info("wake-guard confirmed reason=sustained-move");
                SyncRuntimeState();
                break;

            case WakeDecision.ReTurnOff:
                if (DisplayPower.TryTurnOff(_messageWindow.Handle, out var errorCode))
                {
                    Log.Info("wake-guard action=monitor-off result=ok");
                }
                else
                {
                    _wakeGuard.Reset();
                    Log.Warn($"wake-guard action=monitor-off result=failed win32={errorCode}");
                }

                SyncRuntimeState();
                break;

            case WakeDecision.DisarmOffTimeout:
                Log.Info("wake-guard disarmed reason=off-timeout");
                SyncRuntimeState();
                break;

            case WakeDecision.DisarmRapidLoop:
                Log.Warn("wake-guard disarmed reason=rapid-loop");
                SyncRuntimeState();
                break;
        }
    }

    private void Fire(HotCorner corner)
    {
        TriggerCount++;

        if (_options.DryRun)
        {
            Log.Info($"trigger corner={Describe(corner)} action=monitor-off mode=dry-run");
            return;
        }

        if (_messageWindow.HasDisplayStatusNotification && _config.WakeHoldMilliseconds > 0)
        {
            _wakeGuard.OnCornerDisplayOff(Environment.TickCount64);
            SyncRuntimeState();
        }

        if (DisplayPower.TryTurnOff(_messageWindow.Handle, out var errorCode))
        {
            Log.Info($"trigger corner={Describe(corner)} action=monitor-off result=ok");
        }
        else
        {
            _wakeGuard.Reset();
            Log.Warn($"trigger corner={Describe(corner)} action=monitor-off result=failed win32={errorCode}");
        }

        SyncRuntimeState();
    }

    private void OnDisplayStatusChanged(DisplayStatus status)
    {
        var now = Environment.TickCount64;

        if (_wakeGuard.State == WakeGuardState.DisplayOff && status == DisplayStatus.On)
        {
            var suppressed = SessionState.ShouldSkipAction();
            _lastSessionCheckMs = now;
            if (suppressed != _sessionSuppressed)
            {
                _sessionSuppressed = suppressed;
                Log.Info($"session suppressed={suppressed} pollMs={(suppressed ? SuppressedPollIntervalMs : PollIntervalMs)}");
            }

            if (_sessionSuppressed)
            {
                _wakeGuard.Reset();
                Log.Info("wake-guard disarmed reason=session-suppressed");
                SyncRuntimeState();
                return;
            }
        }

        var transition = _wakeGuard.OnDisplayStatusChanged(status, now);
        if (transition == WakeGuardTransition.EnteredDisplayOff)
        {
            _rawMoveAccumPx = 0;
            _hasVerifyCursor = false;
            Log.Info("wake-guard state=display-off");
            SyncRuntimeState();
        }
        else if (transition == WakeGuardTransition.EnteredVerifying)
        {
            _rawMoveAccumPx = 0;
            if (NativeMethods.GetCursorPos(out var cursor))
            {
                _lastVerifyX = cursor.X;
                _lastVerifyY = cursor.Y;
                _hasVerifyCursor = true;
            }
            else
            {
                _hasVerifyCursor = false;
            }

            Log.Info($"wake-guard state=verifying holdMs={_config.WakeHoldMilliseconds}");
            SyncRuntimeState();
        }
    }

    private void OnPowerSuspendOrResume()
    {
        if (_wakeGuard.State != WakeGuardState.Idle)
        {
            _wakeGuard.Reset();
            Log.Info("wake-guard disarmed reason=power-suspend");
            SyncRuntimeState();
        }
    }

    private void OnIntentionalWakeInput(string reason)
    {
        if (_wakeGuard.OnIntentionalInput())
        {
            Log.Info($"wake-guard cancelled reason={reason}");
            SyncRuntimeState();
        }
    }

    private void OnRawMouseMoved(int distance)
    {
        if (_wakeGuard.State == WakeGuardState.Verifying)
        {
            _rawMoveAccumPx = (int)Math.Min(int.MaxValue, (long)_rawMoveAccumPx + distance);
        }
    }

    private void OnTaskbarCreated()
    {
        // The shell restarted, or the primary display DPI changed. Both invalidate
        // the tray icon and, in the DPI case, the pixel geometry of the corners.
        Log.Info("taskbar-created");
        _icon.Visible = false;
        _icon.Visible = true;
        RebuildLayout("taskbar-created");
    }

    private void OnAlreadyRunning()
    {
        // Starting the app again from the desktop shortcut otherwise looks like
        // nothing happened; point the user at the icon that is already there.
        Log.Info("second instance signalled");
        _icon.ShowBalloonTip(5000, _strings.AppName, _strings.AlreadyRunning, ToolTipIcon.Info);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        // Raised on a SystemEvents thread, so only flag the work here.
        _layoutDirty = true;
    }

    private void RebuildLayout(string reason)
    {
        _layoutDirty = false;
        _lastLayoutAttemptMs = Environment.TickCount64;

        var nextMonitors = MonitorLayout.Select(MonitorLayout.Query(), _config.Scope);
        var unchanged = _monitors.SequenceEqual(nextMonitors);
        _monitors = nextMonitors;
        if (unchanged)
        {
            _detector.ResetDwell();
        }
        else
        {
            _detector.Reset();
        }

        if (reason != "retry")
        {
            Log.Info($"layout reason={reason} scope={_config.Monitors} monitors={_monitors.Count}");
        }
    }

    private void ToggleEnabled()
    {
        _config.Enabled = !_config.Enabled;
        _config.Save();
        _detector.Reset();
        _wakeGuard.Reset();
        SyncRuntimeState();
        Log.Info($"toggled enabled={_config.Enabled}");
    }

    /// <summary>
    /// Synchronises the tray tooltip, polling timer, and Raw Input registration
    /// with the current enabled, wake-guard, and session-suppression states.
    /// </summary>
    private void SyncRuntimeState()
    {
        _icon.Text = _config.Enabled ? _strings.TooltipEnabled : _strings.TooltipDisabled;

        if (!_config.Enabled)
        {
            _timer.Enabled = false;
            _messageWindow.SetRawInputEnabled(false);
            return;
        }

        _messageWindow.SetRawInputEnabled(_wakeGuard.State != WakeGuardState.Idle);

        if (_wakeGuard.State == WakeGuardState.DisplayOff)
        {
            _timer.Enabled = false;
        }
        else if (_wakeGuard.State != WakeGuardState.Idle)
        {
            _timer.Interval = PollIntervalMs;
            _timer.Enabled = true;
        }
        else
        {
            _timer.Interval = _sessionSuppressed ? SuppressedPollIntervalMs : PollIntervalMs;
            _timer.Enabled = true;
        }
    }

    private void OnIconMouseUp(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right)
        {
            return;
        }

        var command = TrayMenu.Show(_messageWindow.Handle, _config, _strings, AutoStart.IsEnabled);
        switch (command)
        {
            case TrayCommand.ToggleEnabled:
                ToggleEnabled();
                break;
            case TrayCommand.ToggleTopLeft:
                ToggleCorner(HotCorner.TopLeft);
                break;
            case TrayCommand.ToggleTopRight:
                ToggleCorner(HotCorner.TopRight);
                break;
            case TrayCommand.ToggleAutoStart:
                AutoStart.Set(!AutoStart.IsEnabled);
                break;
            case TrayCommand.OpenConfig:
                OpenConfigFile();
                break;
            case TrayCommand.ReloadConfig:
                ReloadConfig();
                break;
            case TrayCommand.Exit:
                ExitThread();
                break;
        }
    }

    private void ToggleCorner(HotCorner corner)
    {
        if (corner == HotCorner.TopLeft)
        {
            _config.TopLeft = !_config.TopLeft;
        }
        else
        {
            _config.TopRight = !_config.TopRight;
        }

        _config.Save();
        _detector.Reset();
        Log.Info($"corner toggled corner={Describe(corner)} enabled={(corner == HotCorner.TopLeft ? _config.TopLeft : _config.TopRight)}");
    }

    private void ReloadConfig()
    {
        var reloaded = AppConfig.Load();
        if (reloaded.LoadFailed)
        {
            MessageBox.Show(_strings.ConfigInvalid, _strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _config = reloaded;
        _strings = new Strings(_config.Language);
        _detector = CreateDetector(_config);
        _wakeGuard = new WakeGuard(_config.WakeHoldMilliseconds);
        RebuildLayout("config-reload");
        SyncRuntimeState();
        Log.Info($"config reloaded enabled={_config.Enabled} language={_config.Language} wakeHoldMs={_config.WakeHoldMilliseconds}");
    }

    private void OpenConfigFile()
    {
        try
        {
            if (!File.Exists(AppConfig.FilePath))
            {
                _config.Save();
            }

            Process.Start(new ProcessStartInfo(AppConfig.FilePath) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            Log.Error($"config open failed error=\"{ex.GetType().Name}: {ex.Message}\"");
            MessageBox.Show(_strings.ConfigUnavailable, _strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static CornerDetector CreateDetector(AppConfig config) =>
        new(config.CornerSizeDips, config.DwellMilliseconds);

    private static string Describe(HotCorner corner) => corner switch
    {
        HotCorner.TopLeft => "top-left",
        HotCorner.TopRight => "top-right",
        _ => "none",
    };
}
