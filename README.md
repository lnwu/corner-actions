# 🖱️ Corner Actions

macOS-style hot corners for Windows. Park the pointer in the top-left or top-right
corner of the screen and the display turns off.

## ✨ What it does

- **Top-left / top-right corner** → display off after a 300 ms dwell
- **No window** — it lives in the notification area
- **Won't fire** while you drag, while the screen is locked, during a
  presentation, or in an exclusive full-screen game
- **One action**, and it is not a lock: the session stays unlocked
- **Accidental-wake guard** — after a hot-corner display-off, brief mouse bumps
  turn the display back off; moving continuously for 0.5 s, clicking, or pressing
  a key keeps it on

## 📦 Install

Windows 10 or 11, x64. Building it needs the
[.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)
(`winget install Microsoft.DotNet.SDK.11`, which includes the Desktop Runtime);
running a pre-built copy only needs the
[.NET 11 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/11.0)
(`winget install Microsoft.DotNet.DesktopRuntime.11`).

Build and install from source:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
powershell -ExecutionPolicy Bypass -File scripts\deploy.ps1
```

That installs to `%LOCALAPPDATA%\Programs\CornerActions` and adds a **Corner
Actions** desktop shortcut. Updating runs the same `build.ps1` and
`scripts\deploy.ps1` commands (pass `-Restart` to `deploy.ps1` to relaunch).
For build options, tests, and internals, see [AGENTS.md](AGENTS.md).

## ✋ Use it

1. Start it from the shortcut. A tray icon appears and the feature is on.
2. Push the pointer into a top corner and keep it there for 0.3 s. The display
   turns off; wake it by moving the mouse continuously for 0.5 s, clicking, or
   pressing a key (brief bumps turn it back off).
3. Right-click the tray icon for the menu, double-click it to pause or resume.

## ⚙️ Settings

`%APPDATA%\CornerActions\config.json`, reloaded from the tray menu:

| Key | Default | Notes |
| --- | --- | --- |
| `language` | `"auto"` | `auto`, `en`, `zh` |
| `enabled` | `true` | same as the **Enabled** item in the tray menu |
| `monitors` | `"primary"` | `primary` or `all` |
| `cornerSizeDips` | `4` | 1–64, scaled by monitor DPI |
| `dwellMilliseconds` | `300` | 0–5000 |
| `wakeHoldMilliseconds` | `500` | 0–5000; 0 disables accidental-wake guard |
| `topLeft` / `topRight` | `true` | per-corner switches |

Out-of-range values are clamped. Polling interval, cooldown and re-arm distance
are fixed on purpose.

## 💡 Good to know

- Detection is positional, not window-aware: with the taskbar at the top,
  resting the pointer on the Start button also turns the display off.
- With several monitors, only the primary one has hot corners unless `monitors`
  is `all`. With `all`, a top corner that touches another monitor is skipped,
  because the pointer slides across it; with `primary`, such a corner still
  works but is easy to overshoot.
- Idle cost is about 0.2% of one core. While an exclusive full-screen game or
  the lock screen is in front, polling drops to once a second.
- On Windows, a brief mouse bump still wakes the display momentarily before
  turning it back off, because Windows wakes the monitor in the kernel before
  user-mode apps see input. Over an elevated (Admin) foreground window,
  sustained mouse movement still wakes the display even though Windows blocks
  background key and click notifications.
- Log: `%LOCALAPPDATA%\CornerActions\corner-actions.log`.

## 🗑️ Uninstall

Turn **Start with Windows** off in the tray menu, quit, then delete
`%LOCALAPPDATA%\Programs\CornerActions`, the desktop shortcut,
`%APPDATA%\CornerActions` (settings) and `%LOCALAPPDATA%\CornerActions` (log).

## 📄 License

MIT
