using System.Runtime.InteropServices;

namespace CornerActions;

/// <summary>
/// A hidden window that receives messages the tray icon cannot: the shell's
/// broadcast "TaskbarCreated" message (which also arrives when the primary
/// display DPI changes), the note a second copy of the app leaves on exit,
/// display power and suspend/resume broadcasts, and dynamic Raw Input while
/// verifying a wake.
/// </summary>
internal sealed class MessageWindow : NativeWindow, IDisposable
{
    private const string AlreadyRunningMessage = "CornerActions.AlreadyRunning";

    private readonly uint _taskbarCreated;
    private readonly uint _alreadyRunning;

    private IntPtr _powerNotifyHandle;
    private IntPtr _suspendNotifyHandle;
    private bool _rawInputEnabled;

    internal MessageWindow()
    {
        _taskbarCreated = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        _alreadyRunning = NativeMethods.RegisterWindowMessage(AlreadyRunningMessage);
        CreateHandle(new CreateParams
        {
            Caption = "CornerActions.MessageWindow",
            X = 0,
            Y = 0,
            Width = 0,
            Height = 0,
        });

        var displayStatusGuid = NativeMethods.GUID_SESSION_DISPLAY_STATUS;
        _powerNotifyHandle = NativeMethods.RegisterPowerSettingNotification(
            Handle,
            ref displayStatusGuid,
            NativeMethods.DEVICE_NOTIFY_WINDOW_HANDLE);
        if (_powerNotifyHandle == IntPtr.Zero)
        {
            Log.Warn($"power-notify register failed win32={Marshal.GetLastWin32Error()}");
        }

        _suspendNotifyHandle = NativeMethods.RegisterSuspendResumeNotification(
            Handle,
            NativeMethods.DEVICE_NOTIFY_WINDOW_HANDLE);
        if (_suspendNotifyHandle == IntPtr.Zero)
        {
            Log.Warn($"suspend-notify register failed win32={Marshal.GetLastWin32Error()}");
        }
    }

    internal bool HasDisplayStatusNotification => _powerNotifyHandle != IntPtr.Zero;

    internal event Action? TaskbarCreated;

    /// <summary>Raised when another copy of the app started and exited.</summary>
    internal event Action? AlreadyRunning;

    internal event Action<DisplayStatus>? DisplayStatusChanged;

    internal event Action? PowerSuspendOrResume;

    internal event Action<string>? IntentionalWakeInput;

    internal event Action<int>? RawMouseMoved;

    /// <summary>
    /// Tells the running copy that the user tried to start another one. Posted,
    /// not sent, so the exiting copy never waits on other windows.
    /// </summary>
    internal static void NotifyRunningInstance()
    {
        var message = NativeMethods.RegisterWindowMessage(AlreadyRunningMessage);
        if (message != 0)
        {
            NativeMethods.PostMessageW(NativeMethods.HWND_BROADCAST, (int)message, IntPtr.Zero, IntPtr.Zero);
        }
    }

    internal void SetRawInputEnabled(bool enabled)
    {
        if (enabled == _rawInputEnabled || (enabled && Handle == IntPtr.Zero))
        {
            return;
        }

        var flags = enabled ? NativeMethods.RIDEV_INPUTSINK : NativeMethods.RIDEV_REMOVE;
        var target = enabled ? Handle : IntPtr.Zero;
        NativeMethods.RAWINPUTDEVICE[] devices =
        [
            new()
            {
                UsagePage = NativeMethods.HID_USAGE_PAGE_GENERIC,
                Usage = NativeMethods.HID_USAGE_GENERIC_MOUSE,
                Flags = flags,
                Target = target,
            },
            new()
            {
                UsagePage = NativeMethods.HID_USAGE_PAGE_GENERIC,
                Usage = NativeMethods.HID_USAGE_GENERIC_KEYBOARD,
                Flags = flags,
                Target = target,
            },
        ];

        var registered = NativeMethods.RegisterRawInputDevices(
            devices,
            (uint)devices.Length,
            (uint)Marshal.SizeOf<NativeMethods.RAWINPUTDEVICE>());
        if (registered)
        {
            _rawInputEnabled = enabled;
        }
        else
        {
            Log.Warn($"raw-input {(enabled ? "register" : "unregister")} failed win32={Marshal.GetLastWin32Error()}");
        }
    }

    public void Dispose()
    {
        SetRawInputEnabled(false);

        if (_powerNotifyHandle != IntPtr.Zero)
        {
            NativeMethods.UnregisterPowerSettingNotification(_powerNotifyHandle);
            _powerNotifyHandle = IntPtr.Zero;
        }

        if (_suspendNotifyHandle != IntPtr.Zero)
        {
            NativeMethods.UnregisterSuspendResumeNotification(_suspendNotifyHandle);
            _suspendNotifyHandle = IntPtr.Zero;
        }

        if (Handle != IntPtr.Zero)
        {
            DestroyHandle();
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (_taskbarCreated != 0 && m.Msg == (int)_taskbarCreated)
        {
            TaskbarCreated?.Invoke();
        }
        else if (_alreadyRunning != 0 && m.Msg == (int)_alreadyRunning)
        {
            AlreadyRunning?.Invoke();
        }
        else if (m.Msg == NativeMethods.WM_POWERBROADCAST)
        {
            HandlePowerBroadcast(m);
        }
        else if (m.Msg == NativeMethods.WM_INPUT && m.LParam != IntPtr.Zero)
        {
            HandleRawInput(m.LParam);
        }

        base.WndProc(ref m);
    }

    private void HandlePowerBroadcast(Message m)
    {
        var eventType = (int)m.WParam;
        if (eventType == NativeMethods.PBT_POWERSETTINGCHANGE && m.LParam != IntPtr.Zero)
        {
            var header = Marshal.PtrToStructure<NativeMethods.POWERBROADCAST_SETTING_HEADER>(m.LParam);
            if (header.PowerSetting == NativeMethods.GUID_SESSION_DISPLAY_STATUS && header.DataLength >= sizeof(int))
            {
                var state = Marshal.ReadInt32(m.LParam, Marshal.SizeOf<NativeMethods.POWERBROADCAST_SETTING_HEADER>());
                if (state is 0 or 1 or 2)
                {
                    DisplayStatusChanged?.Invoke((DisplayStatus)state);
                }
            }
        }
        else if (eventType is NativeMethods.PBT_APMSUSPEND or NativeMethods.PBT_APMRESUMEAUTOMATIC)
        {
            PowerSuspendOrResume?.Invoke();
        }
    }

    private void HandleRawInput(IntPtr hRawInput)
    {
        var size = (uint)Marshal.SizeOf<NativeMethods.RAWINPUT>();
        var headerSize = (uint)Marshal.SizeOf<NativeMethods.RAWINPUTHEADER>();
        var read = NativeMethods.GetRawInputData(hRawInput, NativeMethods.RID_INPUT, out var raw, ref size, headerSize);
        if (read == 0 || read == uint.MaxValue)
        {
            return;
        }

        if (raw.Header.Type == NativeMethods.RIM_TYPEKEYBOARD)
        {
            if (raw.Data.Keyboard.VKey != 0xFF && (raw.Data.Keyboard.Flags & NativeMethods.RI_KEY_BREAK) == 0)
            {
                IntentionalWakeInput?.Invoke("key");
            }
        }
        else if (raw.Header.Type == NativeMethods.RIM_TYPEMOUSE)
        {
            if ((raw.Data.Mouse.ButtonFlags & NativeMethods.RI_MOUSE_BUTTON_DOWN_MASK) != 0)
            {
                IntentionalWakeInput?.Invoke("mouse-button");
            }
            else if ((raw.Data.Mouse.Flags & NativeMethods.MOUSE_MOVE_ABSOLUTE) == 0
                && (raw.Data.Mouse.LastX != 0 || raw.Data.Mouse.LastY != 0))
            {
                var distance = (int)Math.Min(
                    int.MaxValue,
                    Math.Abs((long)raw.Data.Mouse.LastX) + Math.Abs((long)raw.Data.Mouse.LastY));
                RawMouseMoved?.Invoke(distance);
            }
        }
    }
}
