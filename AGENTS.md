# Agent guide

Tray-only Windows app: rest the pointer in a top corner and the display turns off.
[README.md](README.md) is the user-facing document; everything about the internals is here.

## Build, test, deploy

The project targets `net11.0-windows` and builds from any OS with the .NET 11 SDK
(`EnableWindowsTargeting` restores the Windows targeting packs on Linux and macOS).
`global.json` asks for 11.0.100 with `rollForward: latestFeature`, so any .NET 11
SDK works and .NET 10 or older is rejected on purpose.

```bash
dotnet build src/CornerActions/CornerActions.csproj
dotnet publish src/CornerActions/CornerActions.csproj -c Release -o dist   # ~500 KB, needs .NET 11 Desktop Runtime
```

On Windows, `.\build.ps1` does the same and `.\build.ps1 -SelfContained` bundles
the runtime (~50 MB, extracted to `%TEMP%\.net` on first launch).

CI (`.github/workflows/ci.yml`) runs the Release build with `-warnaserror` and
then `--selftest` on `windows-latest`, for pushes to `main` and for pull requests.

`scripts\deploy.ps1` installs the result to
`%LOCALAPPDATA%\Programs\CornerActions` and refreshes the desktop shortcut. It
stops the running instance first, because Windows locks a running executable; add
`-Restart` to start it again afterwards. It also tells the shell that the exe's
icon changed (`SHUpdateImage`), because the icon cache is keyed by path and would
otherwise keep the old artwork on the shortcut.

`scripts\make-icon.ps1` regenerates `assets/app.ico`. The file is committed, so
this only runs when the artwork changes. Frames up to 128 px are DIBs because
System.Drawing on .NET Framework renders PNG-compressed frames as garbage; the
256 px frame stays PNG.

## Layout

C# files below live under `src/CornerActions/`.

| File | Responsibility |
| --- | --- |
| `Program.cs` | Entry point, console attachment, single instance, mode dispatch |
| `SingleInstance.cs` | Per-session mutex that keeps a second copy from starting |
| `NativeMethods.cs` | Every P/Invoke the app uses, and nothing else |
| `AppIcon.cs` | Loads the tray icon from the embedded `assets/app.ico` |
| `StartupOptions.cs` | `--selftest`, `--e2e`, `--dry-run`, `--verbose`, `--help` |
| `TrayAppContext.cs` | Tray icon, 50 ms polling loop, monitor cache, session guards |
| `TrayMenu.cs` | Win32 popup menu: builds the `HMENU` and runs `TrackPopupMenuEx` |
| `CornerDetector.cs` | Pure dwell / hysteresis / cooldown state machine |
| `WakeGuard.cs` | Pure accidental-wake state machine (re-turns off display on brief bumps) |
| `MonitorLayout.cs` | `EnumDisplayMonitors` enumeration, scope filter, shared corners, DPI scaling |
| `SessionState.cs` | Locked / full-screen / presentation guard, mouse-button guard |
| `DisplayPower.cs` | `WM_SYSCOMMAND` + `SC_MONITORPOWER` to the app's own window |
| `AppConfig.cs` | JSON settings, clamping, atomic save |
| `Strings.cs` | English and Simplified Chinese UI text |
| `Log.cs` | English, size-capped file log that never throws |
| `AutoStart.cs` | `HKCU\...\Run` entry |
| `MessageWindow.cs` | Hidden window for `TaskbarCreated`, second-copy notice, power broadcasts, and Raw Input |
| `SelfTest.cs` | Assertions over `CornerDetector`, `WakeGuard`, `MonitorLayout`, `Strings`, `AppIcon`, `TrayMenu` |
| `E2ERunner.cs` | Dry-run drive of the real app with a parked pointer |
| `build.ps1` | Publishes `CornerActions.exe` into `dist/` (framework-dependent or `-SelfContained`) |
| `scripts/deploy.ps1` | Installs the published exe, refreshes the desktop shortcut and its cached icon |
| `scripts/make-icon.ps1` | Regenerates `assets/app.ico` |
| `assets/app.ico` | The one copy of the artwork: exe icon and tray icon |

## Invariants

- `CornerDetector` and `WakeGuard` stay pure: no Win32, no clock; time and
  distances arrive as arguments, verified in `SelfTest.cs`. `WakeGuard` guards
  only `CornerActions`-triggered display-off (`--dry-run` never arms it;
  `ReTurnOff` does not increment `TriggerCount`).
- `CornerDetector.ResetDwell()` clears only an in-progress dwell while keeping
  `_firedCorner` and cooldown intact across wake-cancelling clicks, transient
  suppression, and unchanged `DisplaySettingsChanged` layout rebuilds.
- All geometry is physical pixels, because the app is `PerMonitorV2`
  (`ApplicationHighDpiMode`). Never mix in logical units. WFO0003 forbids putting
  DPI settings back into `app.manifest`.
- Rebuild the monitor cache on `TaskbarCreated` (which also re-adds the tray
  icon) and on `DisplaySettingsChanged` (flagged and rebuilt on the next tick).
- Session guards run before detection (polled at most every 250 ms; resets the
  dwell when suppressed or a mouse button is down). On a locked desktop
  `GetCursorPos` can fail; treat failure as "skip this tick", not as "no corner".
- `SessionState` suppresses on `QUNS_NOT_PRESENT`, `QUNS_PRESENTATION_MODE` and
  `QUNS_RUNNING_D3D_FULL_SCREEN`, but deliberately not on `QUNS_BUSY`: that value
  also covers ordinary full-screen windows, and a full-screen terminal or video
  player is where a user actually reaches for the corner. Decided after a live
  test with a full-screen Windows Terminal.
- The action is one `SC_MONITORPOWER=2` sent to the app's own hidden window,
  never `HWND_BROADCAST`: a broadcast reaches every app on the desktop and waits
  on each of them. Log a failure and move on; never retry in a loop.
- Logging must never throw into the caller, and must stay in English.
- Log lines are `{utc} {LEVEL} key=value ...` with lowercase keys; free text is
  quoted and only used where a key cannot carry the meaning:
  `trigger corner=top-left action=monitor-off result=ok`,
  `wake-guard state=verifying holdMs=1000`,
  `layout reason=startup scope=primary monitors=1`, `e2e start ... quns=2`, and
  (verbose only) `suppressed session=True mouseDown=False`,
  `cursor x=1 y=1 corner=none`.
- UI text lives only in `Strings.cs`; Chinese is chosen by system language with
  English as the fallback.
- Do not add configuration keys for timing internals. Poll interval, cooldown and
  hysteresis are fixed on purpose; a user cannot reason about them and the wrong
  value produces "it fires twice" bugs.
- The `Timer` polls at 50 ms only while detection or wake verification is active.
  It stops completely (0 Hz) while disabled or in `WakeGuardState.DisplayOff`,
  and drops to 1 s during suppressed sessions: a tray app waking a full-screen
  game 20 times a second is exactly the kind of thing users blame for lost frames.
- Raw Input (`RIDEV_INPUTSINK`) is registered only while `WakeGuard.State != Idle`
  (zero idle overhead) and removed via `RIDEV_REMOVE` upon returning to `Idle`.

## Settings

User-facing keys, ranges, and defaults live in [README.md](README.md).
Internals in `AppConfig.cs`:

- `%APPDATA%\CornerActions\config.json` is camelCase, indented, and tolerates
  comments and trailing commas on read; saves write to a `.tmp` sibling and
  replace atomically.
- `AppConfig.Normalize()` clamps every value on read and on save; unknown or
  misspelled values fall back to defaults.
- A malformed file is logged and defaults are used for that run; `Save()` checks
  `LoadFailed` and refuses to overwrite the file while it still exists, so a
  tray-menu toggle cannot clobber a half-edited config.

## Testing

| Command | Touches the desktop? | Use |
| --- | --- | --- |
| `--selftest` | No | Safe anywhere, including CI |
| `--dry-run` | Shows a tray icon, logs only | Manual checks; never switches the display off |
| `--e2e` | **Moves the real pointer for ~2.5 s** | Ask the human before running it on their machine |

`--e2e` fails at once, without moving the pointer, when another copy of the app
is running: exit the installed copy first.

`--e2e` also fails when `SessionState` is suppressing (see Invariants above).
Read the log line `e2e start ... quns=N` before blaming detection (`quns=2` is
`QUNS_BUSY` and does not block).

Never run a live (non `--dry-run`) trigger while someone is using the machine: it
turns off their screen.

## Platform facts already paid for

- `SC_MONITORPOWER` with `lParam = 2` is the documented "display off" command:
  <https://learn.microsoft.com/windows/win32/menurc/wm-syscommand>
- `TaskbarCreated` is broadcast after a shell restart **and** when the primary
  display DPI changes:
  <https://learn.microsoft.com/windows/win32/shell/taskbar>
- `GetCursorPos` needs the input desktop; it is not valid on the lock screen or a
  secure desktop: <https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-getcursorpos>
- `SHQueryUserNotificationState` reports full-screen and presentation states, but
  sends no notification when a full-screen app starts or stops, so it has to be
  polled: <https://learn.microsoft.com/windows/win32/api/shellapi/nf-shellapi-shqueryusernotificationstate>
- `GetDpiForMonitor` is documented as "not DPI aware"; it still reports the real
  per-monitor DPI for a `PerMonitorV2` process, which is why it is used here:
  <https://learn.microsoft.com/windows/win32/api/shellscalingapi/nf-shellscalingapi-getdpiformonitor>
- The tray menu is a Win32 `HMENU`, not a `ContextMenuStrip`: ToolStrip paints its
  own Office-era chrome and ignores the shell's theme. `SetForegroundWindow`
  before and `PostMessage(WM_NULL)` after are not optional - without them the menu
  does not dismiss when the user clicks elsewhere.
- The `Run` value is a command line limited to 260 characters and may be started
  late by the system: <https://learn.microsoft.com/windows/win32/setupapi/run-and-runonce-registry-keys>
- `GUID_SESSION_DISPLAY_STATUS` (`RegisterPowerSettingNotification`) and
  `RegisterSuspendResumeNotification` deliver interactive-session display off/on
  and Modern Standby suspend/resume `WM_POWERBROADCAST` events:
  <https://learn.microsoft.com/windows/win32/power/power-setting-guids>,
  <https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-registersuspendresumenotification>
- `RegisterRawInputDevices` (`RIDEV_INPUTSINK`; unregistered via `RIDEV_REMOVE`
  with `hwndTarget = NULL`) delivers background `WM_INPUT`, but UIPI withholds it
  over elevated foreground windows; `GetCursorPos` delta and `AnyMouseButtonDown`
  polling cover that gap:
  <https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-registerrawinputdevices>

## Open questions

- Dark mode for the tray menu would need the undocumented `SetPreferredAppMode`
  (uxtheme ordinal 135) or `SetWindowCompositionAttribute`. The owner runs the
  light theme, so nothing here has been tested in dark mode.
- `monitors: "all"` is covered by unit checks only; it has never run on a real
  multi-monitor desktop.
