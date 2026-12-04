using System.Runtime.InteropServices;

namespace CornerActions;

/// <summary>
/// Built-in checks for the corner logic and the embedded artwork. Needs no desktop
/// session and no input devices, and returns 0 only when every check passes.
/// </summary>
internal static class SelfTest
{
    internal static int Run()
    {
        var checks = 0;
        var failures = 0;

        Console.WriteLine("corner-actions selftest");

        // A 1920x1080 primary display at 100% scaling.
        MonitorInfo[] primary = [Monitor(0, 0, 1920, 1080)];

        // Entering the corner is not enough; the pointer has to stay for 300 ms.
        var detector = NewDetector();
        Check("entry alone does not fire", detector.Evaluate(primary, true, true, 2, 2, 0) == HotCorner.None);
        Check("dwell not yet elapsed", detector.Evaluate(primary, true, true, 2, 2, 299) == HotCorner.None);
        Check("fires after 300 ms of dwell", detector.Evaluate(primary, true, true, 2, 2, 300) == HotCorner.TopLeft);

        // The zone is 4 device-independent pixels wide at 100% scaling.
        detector = NewDetector();
        Check("4 px is outside the zone", detector.Evaluate(primary, true, true, 4, 0, 0) == HotCorner.None);
        Check("still outside after a second sample",
            detector.Evaluate(primary, true, true, 4, 0, 5000) == HotCorner.None);

        detector = NewDetector();
        Check("3 px is inside the zone", detector.Evaluate(primary, true, true, 3, 0, 0) == HotCorner.None);
        Check("3 px fires after dwell", detector.Evaluate(primary, true, true, 3, 0, 300) == HotCorner.TopLeft);

        detector = NewDetector();
        Check("below the corner is not a hit", detector.Evaluate(primary, true, true, 0, 4, 0) == HotCorner.None);

        // A parked pointer must never fire twice.
        detector = NewDetector();
        detector.Evaluate(primary, true, true, 2, 2, 0);
        Check("first fire", detector.Evaluate(primary, true, true, 2, 2, 300) == HotCorner.TopLeft);
        Check("no repeat while parked", detector.Evaluate(primary, true, true, 2, 2, 1000) == HotCorner.None);
        Check("still no repeat later", detector.Evaluate(primary, true, true, 2, 2, 5000) == HotCorner.None);

        // Re-arming requires leaving the corner and the 2 s cooldown.
        detector = NewDetector();
        detector.Evaluate(primary, true, true, 2, 2, 0);
        detector.Evaluate(primary, true, true, 2, 2, 300);
        Check("leaving does not fire", detector.Evaluate(primary, true, true, 200, 200, 400) == HotCorner.None);
        Check("re-entry starts a new dwell", detector.Evaluate(primary, true, true, 2, 2, 500) == HotCorner.None);
        Check("cooldown blocks a quick re-entry",
            detector.Evaluate(primary, true, true, 2, 2, 800) == HotCorner.None);
        Check("cooldown still blocking just before it expires",
            detector.Evaluate(primary, true, true, 2, 2, 2299) == HotCorner.None);
        Check("fires after cooldown and dwell", detector.Evaluate(primary, true, true, 2, 2, 2300) == HotCorner.TopLeft);

        // Hysteresis: 4 extra pixels are required before the corner re-arms.
        detector = NewDetector();
        detector.Evaluate(primary, true, true, 2, 2, 0);
        detector.Evaluate(primary, true, true, 2, 2, 300);
        Check("inside hysteresis margin stays latched",
            detector.Evaluate(primary, true, true, 7, 0, 700) == HotCorner.None);
        Check("outside hysteresis margin re-arms",
            detector.Evaluate(primary, true, true, 8, 0, 700) == HotCorner.None);
        Check("back inside after re-arm starts a new dwell",
            detector.Evaluate(primary, true, true, 2, 2, 900) == HotCorner.None);
        Check("re-armed corner fires after cooldown",
            detector.Evaluate(primary, true, true, 2, 2, 2400) == HotCorner.TopLeft);

        // Leaving resets the dwell timer instead of accumulating it.
        detector = NewDetector();
        detector.Evaluate(primary, true, true, 2, 2, 0);
        detector.Evaluate(primary, true, true, 200, 200, 200);
        detector.Evaluate(primary, true, true, 2, 2, 250);
        Check("dwell restarted after leaving",
            detector.Evaluate(primary, true, true, 2, 2, 400) == HotCorner.None);
        Check("dwell completes after the restart",
            detector.Evaluate(primary, true, true, 2, 2, 600) == HotCorner.TopLeft);

        // Disabled corners stay silent.
        detector = NewDetector();
        Check("disabled top-left never fires",
            detector.Evaluate(primary, false, true, 2, 2, 0) == HotCorner.None &&
            detector.Evaluate(primary, false, true, 2, 2, 5000) == HotCorner.None);

        // Top-right is measured from the right edge of the monitor.
        detector = NewDetector();
        Check("top-right inside", detector.Evaluate(primary, true, true, 1919, 0, 0) == HotCorner.None);
        Check("top-right fires", detector.Evaluate(primary, true, true, 1919, 0, 300) == HotCorner.TopRight);

        // Multi-monitor scope. The second display is taller and bottom-aligned, so
        // its top-left corner sits above the primary one and is an outer corner.
        MonitorInfo[] all =
        [
            Monitor(0, 0, 1920, 1080),
            Monitor(1920, -360, 2560, 1440, dpi: 144, primary: false),
        ];

        var primaryOnly = MonitorLayout.Select(all, MonitorScope.Primary);
        detector = NewDetector();
        Check("primary scope has one monitor", primaryOnly.Count == 1);
        Check("primary scope ignores the second monitor corner",
            detector.Evaluate(primaryOnly, true, true, 1921, -359, 5000) == HotCorner.None);

        var everyMonitor = MonitorLayout.Select(all, MonitorScope.All);
        detector = NewDetector();
        Check("all scope has two monitors", everyMonitor.Count == 2);
        Check("all scope entry", detector.Evaluate(everyMonitor, true, true, 1921, -359, 0) == HotCorner.None);
        Check("all scope fires", detector.Evaluate(everyMonitor, true, true, 1921, -359, 300) == HotCorner.TopLeft);

        // 4 DIP at 150% scaling is 6 physical pixels.
        detector = NewDetector();
        Check("150% zone includes 5 px", detector.Evaluate(everyMonitor, true, true, 1925, -359, 0) == HotCorner.None);
        Check("150% zone fires", detector.Evaluate(everyMonitor, true, true, 1925, -359, 300) == HotCorner.TopLeft);

        detector = NewDetector();
        Check("150% zone excludes 6 px", detector.Evaluate(everyMonitor, true, true, 1926, -359, 5000) == HotCorner.None);

        // Side by side with aligned tops: the pointer slides from one display into
        // the other across the inner corners, so only the outer two are hot.
        MonitorInfo[] sideBySide =
        [
            Monitor(0, 0, 1920, 1080),
            Monitor(1920, 0, 1920, 1080, primary: false),
        ];

        var aligned = MonitorLayout.Select(sideBySide, MonitorScope.All);
        detector = NewDetector();
        detector.Evaluate(aligned, true, true, 1919, 0, 0);
        Check("shared top-right stays quiet", detector.Evaluate(aligned, true, true, 1919, 0, 5000) == HotCorner.None);

        detector = NewDetector();
        detector.Evaluate(aligned, true, true, 1920, 0, 0);
        Check("shared top-left stays quiet", detector.Evaluate(aligned, true, true, 1920, 0, 5000) == HotCorner.None);

        detector = NewDetector();
        detector.Evaluate(aligned, true, true, 0, 0, 0);
        Check("outer top-left still fires", detector.Evaluate(aligned, true, true, 0, 0, 300) == HotCorner.TopLeft);

        detector = NewDetector();
        detector.Evaluate(aligned, true, true, 3839, 0, 0);
        Check("outer top-right still fires", detector.Evaluate(aligned, true, true, 3839, 0, 300) == HotCorner.TopRight);

        // The primary scope has no other top-right corner, so it keeps the shared one.
        var alignedPrimary = MonitorLayout.Select(sideBySide, MonitorScope.Primary);
        detector = NewDetector();
        detector.Evaluate(alignedPrimary, true, true, 1919, 0, 0);
        Check("primary scope keeps a shared corner",
            detector.Evaluate(alignedPrimary, true, true, 1919, 0, 300) == HotCorner.TopRight);

        // Negative coordinates, as used by a monitor placed left of the primary one.
        MonitorInfo[] leftOfPrimary = [Monitor(-1920, 0, 1920, 1080, primary: false)];
        detector = NewDetector();
        Check("negative coordinates entry",
            detector.Evaluate(leftOfPrimary, true, true, -1919, 1, 0) == HotCorner.None);
        Check("negative coordinates fires",
            detector.Evaluate(leftOfPrimary, true, true, -1919, 1, 300) == HotCorner.TopLeft);

        // UI language: Chinese for any Chinese locale, English otherwise.
        Check("zh-CN id is Chinese", Strings.IsChineseUiLanguage(0x0804));
        Check("zh-TW id is Chinese", Strings.IsChineseUiLanguage(0x0404));
        Check("en-US id is not Chinese", !Strings.IsChineseUiLanguage(0x0409));
        var zhStrings = new Strings("zh");
        var enStrings = new Strings("en");
        Check("forced zh resolves to zh", zhStrings.Code == "zh" && enStrings.Code == "en");
        Check("forced languages have different menu text",
            zhStrings.MenuEnabled != enStrings.MenuEnabled);

        // The tray icon is loaded from the embedded copy of assets/app.ico; a wrong
        // LogicalName would only show up as a missing icon at runtime.
        using (var icon = AppIcon.Load())
        {
            Check("embedded app icon loads", icon.Width >= 16 && icon.Height >= 16);
        }

        // The tray menu must keep its full set of entries, separators included.
        var menu = TrayMenu.Build(new AppConfig(), new Strings("en"), autoStartEnabled: false);
        Check("tray menu builds", menu != IntPtr.Zero);
        if (menu != IntPtr.Zero)
        {
            Check("tray menu item count", NativeMethods.GetMenuItemCount(menu) == 11);
            NativeMethods.DestroyMenu(menu);
        }

        // Corner size never collapses to zero, even for a 1 DIP configuration.
        Check("corner size clamps to 2 px", MonitorLayout.CornerSizePx(primary[0], 1) == 2);

        // ResetDwell cancels an in-progress dwell without clearing a latched corner or cooldown.
        detector = NewDetector();
        detector.Evaluate(primary, true, true, 2, 2, 0);
        detector.Evaluate(primary, true, true, 2, 2, 200);
        detector.ResetDwell();
        Check("ResetDwell cancels in-progress dwell",
            detector.Evaluate(primary, true, true, 2, 2, 350) == HotCorner.None);
        Check("restarted dwell not yet elapsed after ResetDwell",
            detector.Evaluate(primary, true, true, 2, 2, 649) == HotCorner.None);
        Check("restarted dwell fires 300 ms after ResetDwell",
            detector.Evaluate(primary, true, true, 2, 2, 650) == HotCorner.TopLeft);

        detector = NewDetector();
        detector.Evaluate(primary, true, true, 2, 2, 0);
        Check("ResetDwell latch check initial fire",
            detector.Evaluate(primary, true, true, 2, 2, 300) == HotCorner.TopLeft);
        detector.ResetDwell();
        Check("ResetDwell keeps parked corner latched at 600 ms",
            detector.Evaluate(primary, true, true, 2, 2, 600) == HotCorner.None);
        Check("ResetDwell keeps parked corner latched at 5000 ms",
            detector.Evaluate(primary, true, true, 2, 2, 5000) == HotCorner.None);

        detector = NewDetector();
        detector.Evaluate(primary, true, true, 2, 2, 0);
        detector.Evaluate(primary, true, true, 2, 2, 300);
        detector.ResetDwell();
        detector.Evaluate(primary, true, true, 200, 200, 400);
        detector.Evaluate(primary, true, true, 2, 2, 500);
        Check("ResetDwell preserves cooldown on quick re-entry",
            detector.Evaluate(primary, true, true, 2, 2, 800) == HotCorner.None);
        Check("preserved cooldown still allows firing once elapsed",
            detector.Evaluate(primary, true, true, 2, 2, 2300) == HotCorner.TopLeft);

        // WakeGuard: disabled when wakeHoldMs is zero or negative.
        var guard = new WakeGuard(0);
        guard.OnCornerDisplayOff(0);
        Check("wake guard disabled at 0 ms stays Idle", guard.State == WakeGuardState.Idle);

        guard = new WakeGuard(-100);
        guard.OnCornerDisplayOff(0);
        Check("wake guard disabled at negative ms stays Idle", guard.State == WakeGuardState.Idle);

        // Idle guard ignores display power transitions (Windows idle off is never guarded).
        guard = new WakeGuard(1000);
        Check("Idle guard ignores DisplayStatus.Off",
            guard.OnDisplayStatusChanged(DisplayStatus.Off, 100) == WakeGuardTransition.None &&
            guard.State == WakeGuardState.Idle);
        Check("Idle guard ignores DisplayStatus.On",
            guard.OnDisplayStatusChanged(DisplayStatus.On, 200) == WakeGuardTransition.None &&
            guard.State == WakeGuardState.Idle);

        // ArmedPendingOff disarms if DisplayStatus.Off is not observed within 5000 ms.
        guard = new WakeGuard(1000);
        guard.OnCornerDisplayOff(0);
        Check("ArmedPendingOff stays armed at 4999 ms",
            guard.Evaluate(0, 4999) == WakeDecision.None &&
            guard.State == WakeGuardState.ArmedPendingOff);
        Check("ArmedPendingOff disarms at 5000 ms timeout",
            guard.Evaluate(0, 5000) == WakeDecision.DisarmOffTimeout &&
            guard.State == WakeGuardState.Idle);

        // Brief accidental bump: stillness and 1-px jitter re-off the display after 350 ms.
        guard = new WakeGuard(1000);
        guard.OnCornerDisplayOff(0);
        Check("ArmedPendingOff enters DisplayOff on DisplayStatus.Off",
            guard.OnDisplayStatusChanged(DisplayStatus.Off, 100) == WakeGuardTransition.EnteredDisplayOff &&
            guard.State == WakeGuardState.DisplayOff);
        Check("DisplayOff enters Verifying on DisplayStatus.On",
            guard.OnDisplayStatusChanged(DisplayStatus.On, 1000) == WakeGuardTransition.EnteredVerifying &&
            guard.State == WakeGuardState.Verifying);
        Check("stillness before gap returns None", guard.Evaluate(0, 1200) == WakeDecision.None);
        Check("1-px noise before 350 ms gap returns None",
            guard.Evaluate(1, 1349) == WakeDecision.None &&
            guard.State == WakeGuardState.Verifying);
        Check("accidental bump triggers ReTurnOff at 350 ms gap",
            guard.Evaluate(1, 1350) == WakeDecision.ReTurnOff &&
            guard.State == WakeGuardState.ArmedPendingOff);
        Check("subsequent DisplayStatus.Off returns to DisplayOff",
            guard.OnDisplayStatusChanged(DisplayStatus.Off, 1450) == WakeGuardTransition.EnteredDisplayOff &&
            guard.State == WakeGuardState.DisplayOff);

        // Brief movement stopping before 1000 ms re-offs after the 350 ms gap.
        guard = new WakeGuard(1000);
        guard.OnCornerDisplayOff(0);
        guard.OnDisplayStatusChanged(DisplayStatus.Off, 100);
        guard.OnDisplayStatusChanged(DisplayStatus.On, 1000);
        Check("brief move stays Verifying",
            guard.Evaluate(10, 1050) == WakeDecision.None &&
            guard.Evaluate(10, 1300) == WakeDecision.None &&
            guard.Evaluate(10, 1500) == WakeDecision.None);
        Check("stop after brief move returns None at 1849 ms",
            guard.Evaluate(0, 1849) == WakeDecision.None &&
            guard.State == WakeGuardState.Verifying);
        Check("stop after brief move triggers ReTurnOff at 1850 ms",
            guard.Evaluate(0, 1850) == WakeDecision.ReTurnOff &&
            guard.State == WakeGuardState.ArmedPendingOff);

        // Sustained movement with a short pause (< 350 ms) confirms wake at 1000 ms.
        guard = new WakeGuard(1000);
        guard.OnCornerDisplayOff(0);
        guard.OnDisplayStatusChanged(DisplayStatus.Off, 100);
        guard.OnDisplayStatusChanged(DisplayStatus.On, 1000);
        Check("sustained move starts at 1050 ms", guard.Evaluate(10, 1050) == WakeDecision.None);
        Check("250 ms pause does not cancel move streak",
            guard.Evaluate(0, 1250) == WakeDecision.None &&
            guard.Evaluate(10, 1300) == WakeDecision.None);
        Check("sustained move before 1000 ms stays Verifying",
            guard.Evaluate(10, 1550) == WakeDecision.None &&
            guard.Evaluate(10, 1800) == WakeDecision.None &&
            guard.Evaluate(10, 2049) == WakeDecision.None);
        Check("sustained move confirms wake at 2050 ms",
            guard.Evaluate(10, 2050) == WakeDecision.ConfirmWake &&
            guard.State == WakeGuardState.Idle);

        // Delayed tick (> 350 ms gap) with active movement restarts the streak instead of re-offing.
        guard = new WakeGuard(1000);
        guard.OnCornerDisplayOff(0);
        guard.OnDisplayStatusChanged(DisplayStatus.Off, 100);
        guard.OnDisplayStatusChanged(DisplayStatus.On, 1000);
        guard.Evaluate(10, 1050);
        Check("delayed tick with active movement does not ReTurnOff or immediately ConfirmWake",
            guard.Evaluate(20, 1500) == WakeDecision.None &&
            guard.State == WakeGuardState.Verifying);
        Check("restarted streak does not confirm at prior 2050 ms deadline",
            guard.Evaluate(10, 1800) == WakeDecision.None &&
            guard.Evaluate(10, 2050) == WakeDecision.None &&
            guard.Evaluate(10, 2300) == WakeDecision.None &&
            guard.Evaluate(10, 2499) == WakeDecision.None);
        Check("restarted streak confirms wake at 2500 ms",
            guard.Evaluate(10, 2500) == WakeDecision.ConfirmWake &&
            guard.State == WakeGuardState.Idle);

        guard = new WakeGuard(1000);
        guard.OnCornerDisplayOff(0);
        guard.OnDisplayStatusChanged(DisplayStatus.Off, 100);
        guard.OnDisplayStatusChanged(DisplayStatus.On, 1000);
        Check("delayed first tick with movement returns None",
            guard.Evaluate(10, 1400) == WakeDecision.None &&
            guard.State == WakeGuardState.Verifying);

        // Intentional input disarms every active state and is a no-op when Idle.
        guard = new WakeGuard(1000);
        Check("intentional input while Idle returns false",
            !guard.OnIntentionalInput() && guard.State == WakeGuardState.Idle);

        guard.OnCornerDisplayOff(0);
        Check("intentional input disarms ArmedPendingOff",
            guard.OnIntentionalInput() && guard.State == WakeGuardState.Idle);

        guard.OnCornerDisplayOff(0);
        guard.OnDisplayStatusChanged(DisplayStatus.Off, 100);
        Check("intentional input disarms DisplayOff",
            guard.OnIntentionalInput() && guard.State == WakeGuardState.Idle);

        guard.OnCornerDisplayOff(0);
        guard.OnDisplayStatusChanged(DisplayStatus.Off, 100);
        guard.OnDisplayStatusChanged(DisplayStatus.On, 1000);
        Check("intentional input disarms Verifying",
            guard.OnIntentionalInput() && guard.State == WakeGuardState.Idle);

        // DisplayStatus.Off during Verifying transitions cleanly back to DisplayOff.
        guard = new WakeGuard(1000);
        guard.OnCornerDisplayOff(0);
        guard.OnDisplayStatusChanged(DisplayStatus.Off, 100);
        guard.OnDisplayStatusChanged(DisplayStatus.On, 1000);
        Check("Verifying + DisplayStatus.Off returns to DisplayOff",
            guard.OnDisplayStatusChanged(DisplayStatus.Off, 1100) == WakeGuardTransition.EnteredDisplayOff &&
            guard.State == WakeGuardState.DisplayOff);

        // Rapid-loop protection: 3 consecutive re-offs (each within 15 s of the previous) succeed; the 4th disarms.
        guard = new WakeGuard(1000);
        guard.OnCornerDisplayOff(0);
        var rapidReOffsOk = true;
        for (var cycle = 0; cycle < 3; cycle++)
        {
            var baseMs = cycle * 1000L;
            guard.OnDisplayStatusChanged(DisplayStatus.Off, baseMs + 100);
            guard.OnDisplayStatusChanged(DisplayStatus.On, baseMs + 500);
            rapidReOffsOk &= guard.Evaluate(0, baseMs + 850) == WakeDecision.ReTurnOff &&
                guard.State == WakeGuardState.ArmedPendingOff;
        }

        Check("first 3 rapid re-offs return ReTurnOff", rapidReOffsOk);
        guard.OnDisplayStatusChanged(DisplayStatus.Off, 3100);
        guard.OnDisplayStatusChanged(DisplayStatus.On, 3500);
        Check("4th rapid re-off triggers DisarmRapidLoop",
            guard.Evaluate(0, 3850) == WakeDecision.DisarmRapidLoop &&
            guard.State == WakeGuardState.Idle);

        // Bumps spaced > 15 s apart reset the rapid counter and keep re-offing past 4 cycles.
        guard = new WakeGuard(1000);
        guard.OnCornerDisplayOff(0);
        guard.OnDisplayStatusChanged(DisplayStatus.Off, 100);
        var spacedBumpsOk = true;
        for (var cycle = 0; cycle < 5; cycle++)
        {
            var wakeMs = 1000L + cycle * 20_000L;
            guard.OnDisplayStatusChanged(DisplayStatus.On, wakeMs);
            spacedBumpsOk &= guard.Evaluate(0, wakeMs + 350) == WakeDecision.ReTurnOff &&
                guard.State == WakeGuardState.ArmedPendingOff;
            guard.OnDisplayStatusChanged(DisplayStatus.Off, wakeMs + 450);
        }

        Check("spaced bumps > 15 s apart keep returning ReTurnOff past 4 cycles", spacedBumpsOk);

        // AppConfig.WakeHoldMilliseconds default and clamping.
        Check("default WakeHoldMilliseconds is 1000", new AppConfig().WakeHoldMilliseconds == 1000);
        Check("negative WakeHoldMilliseconds clamps to 0",
            new AppConfig { WakeHoldMilliseconds = -1 }.Normalize().WakeHoldMilliseconds == 0);
        Check("zero WakeHoldMilliseconds stays 0",
            new AppConfig { WakeHoldMilliseconds = 0 }.Normalize().WakeHoldMilliseconds == 0);
        Check("1000 WakeHoldMilliseconds stays 1000",
            new AppConfig { WakeHoldMilliseconds = 1000 }.Normalize().WakeHoldMilliseconds == 1000);
        Check("excessive WakeHoldMilliseconds clamps to 5000",
            new AppConfig { WakeHoldMilliseconds = 99999 }.Normalize().WakeHoldMilliseconds == 5000);

        // Native x64 struct sizes and offsets for power notifications and raw input.
        Check("POWERBROADCAST_SETTING_HEADER size is 20",
            Marshal.SizeOf<NativeMethods.POWERBROADCAST_SETTING_HEADER>() == 20);
        Check("RAWINPUTDEVICE size is 16",
            Marshal.SizeOf<NativeMethods.RAWINPUTDEVICE>() == 16);
        Check("RAWINPUTHEADER size is 24",
            Marshal.SizeOf<NativeMethods.RAWINPUTHEADER>() == 24);
        Check("RAWMOUSE size is 24",
            Marshal.SizeOf<NativeMethods.RAWMOUSE>() == 24);
        Check("RAWMOUSE.ButtonFlags offset is 4",
            Marshal.OffsetOf<NativeMethods.RAWMOUSE>(nameof(NativeMethods.RAWMOUSE.ButtonFlags)) == (nint)4);
        Check("RAWMOUSE.LastX offset is 12",
            Marshal.OffsetOf<NativeMethods.RAWMOUSE>(nameof(NativeMethods.RAWMOUSE.LastX)) == (nint)12);
        Check("RAWMOUSE.LastY offset is 16",
            Marshal.OffsetOf<NativeMethods.RAWMOUSE>(nameof(NativeMethods.RAWMOUSE.LastY)) == (nint)16);
        Check("RAWKEYBOARD size is 16",
            Marshal.SizeOf<NativeMethods.RAWKEYBOARD>() == 16);
        Check("RAWKEYBOARD.Flags offset is 2",
            Marshal.OffsetOf<NativeMethods.RAWKEYBOARD>(nameof(NativeMethods.RAWKEYBOARD.Flags)) == (nint)2);
        Check("RAWKEYBOARD.VKey offset is 6",
            Marshal.OffsetOf<NativeMethods.RAWKEYBOARD>(nameof(NativeMethods.RAWKEYBOARD.VKey)) == (nint)6);
        Check("RAWINPUT size is 48",
            Marshal.SizeOf<NativeMethods.RAWINPUT>() == 48);
        Check("RAWINPUT.Data offset is 24",
            Marshal.OffsetOf<NativeMethods.RAWINPUT>(nameof(NativeMethods.RAWINPUT.Data)) == (nint)24);

        var summary = $"selftest {(failures == 0 ? "PASS" : "FAIL")} checks={checks} failures={failures}";
        Console.WriteLine(summary);
        Log.Info(summary);
        return failures == 0 ? 0 : 1;

        void Check(string name, bool condition)
        {
            checks++;
            if (condition)
            {
                Console.WriteLine($"ok   {name}");
                return;
            }

            failures++;
            Console.WriteLine($"FAIL {name}");
            Log.Error($"selftest check failed name=\"{name}\"");
        }
    }

    private static CornerDetector NewDetector() => new(cornerSizeDips: 4, dwellMs: 300);

    private static MonitorInfo Monitor(int left, int top, int width, int height, int dpi = 96, bool primary = true) =>
        new(
            primary ? @"\\.\DISPLAY1" : @"\\.\DISPLAY2",
            left,
            top,
            left + width,
            top + height,
            dpi,
            primary);
}
