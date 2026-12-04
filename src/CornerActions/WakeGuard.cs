namespace CornerActions;

internal enum DisplayStatus
{
    Off = 0,
    On = 1,
    Dimmed = 2,
}

internal enum WakeGuardState
{
    Idle = 0,
    ArmedPendingOff = 1,
    DisplayOff = 2,
    Verifying = 3,
}

internal enum WakeGuardTransition
{
    None = 0,
    EnteredDisplayOff = 1,
    EnteredVerifying = 2,
}

internal enum WakeDecision
{
    None = 0,
    ConfirmWake = 1,
    ReTurnOff = 2,
    DisarmOffTimeout = 3,
    DisarmRapidLoop = 4,
}

/// <summary>
/// Distinguishes intentional mouse wakes from accidental nudges after a hot
/// corner turns the display off. This type is pure: it owns no timers, touches
/// no Win32 API, and takes timestamps and movement distances as arguments, so
/// every transition can be exercised in <see cref="SelfTest"/>.
///
/// State machine:
///   Idle            --OnCornerDisplayOff (wakeHoldMs &gt; 0)--&gt; ArmedPendingOff
///   ArmedPendingOff --DisplayStatus.Off--&gt;                   DisplayOff
///   ArmedPendingOff --OffConfirmTimeoutMs elapsed--&gt;         Idle (DisarmOffTimeout)
///   DisplayOff      --DisplayStatus.On--&gt;                    Verifying
///   Verifying       --DisplayStatus.Off--&gt;                   DisplayOff
///   Verifying       --sustained movement &gt;= wakeHoldMs--&gt;    Idle (ConfirmWake)
///   Verifying       --no movement for MovementGapMs--&gt;       ArmedPendingOff (ReTurnOff)
///                                                            or Idle (DisarmRapidLoop)
///   non-Idle        --OnIntentionalInput--&gt;                  Idle
/// </summary>
internal sealed class WakeGuard
{
    /// <summary>
    /// Maximum time to wait for the display to report <see cref="DisplayStatus.Off"/>
    /// after turning it off before disarming.
    /// </summary>
    private const int OffConfirmTimeoutMs = 5000;

    /// <summary>
    /// Maximum pause between movement samples while verifying a wake; an idle
    /// gap at least this long treats the wake as accidental and re-offs the display.
    /// </summary>
    private const int MovementGapMs = 350;

    /// <summary>
    /// Minimum cursor movement per tick, in physical pixels, that counts as
    /// active motion during verification.
    /// </summary>
    private const int MinMoveStepPx = 2;

    /// <summary>
    /// Maximum interval between consecutive re-offs that counts toward a rapid
    /// re-off loop (e.g. a faulty sensor or wake source fighting the guard).
    /// </summary>
    private const int RapidCycleWindowMs = 15_000;

    /// <summary>
    /// Maximum number of consecutive re-offs, each within
    /// <see cref="RapidCycleWindowMs"/> of the previous re-off, allowed before
    /// the guard disarms itself.
    /// </summary>
    private const int MaxRapidReOffs = 3;

    private readonly int _wakeHoldMs;

    private long _armedAtMs;
    private bool _hasMoved;
    private long _moveStartMs;
    private long _lastMoveMs;
    private int _rapidReOffCount;
    private long _lastReOffMs;

    internal WakeGuard(int wakeHoldMs)
    {
        _wakeHoldMs = Math.Max(0, wakeHoldMs);
    }

    internal WakeGuardState State { get; private set; } = WakeGuardState.Idle;

    /// <summary>
    /// Arms the guard after a hot corner requests the display to turn off.
    /// Does nothing when the feature is disabled (<c>wakeHoldMs == 0</c>).
    /// </summary>
    internal void OnCornerDisplayOff(long nowMs)
    {
        if (_wakeHoldMs == 0)
        {
            return;
        }

        _hasMoved = false;
        _moveStartMs = 0;
        _lastMoveMs = 0;
        _rapidReOffCount = 0;
        _lastReOffMs = 0;
        State = WakeGuardState.ArmedPendingOff;
        _armedAtMs = nowMs;
    }

    /// <summary>
    /// Feeds a display power status notification and returns any state
    /// transition that occurred.
    /// </summary>
    internal WakeGuardTransition OnDisplayStatusChanged(DisplayStatus status, long nowMs)
    {
        switch (State)
        {
            case WakeGuardState.ArmedPendingOff when status == DisplayStatus.Off:
                State = WakeGuardState.DisplayOff;
                return WakeGuardTransition.EnteredDisplayOff;

            case WakeGuardState.DisplayOff when status == DisplayStatus.On:
                State = WakeGuardState.Verifying;
                _lastMoveMs = nowMs;
                _hasMoved = false;
                _moveStartMs = 0;
                return WakeGuardTransition.EnteredVerifying;

            case WakeGuardState.Verifying when status == DisplayStatus.Off:
                State = WakeGuardState.DisplayOff;
                _hasMoved = false;
                _moveStartMs = 0;
                _lastMoveMs = 0;
                return WakeGuardTransition.EnteredDisplayOff;

            default:
                return WakeGuardTransition.None;
        }
    }

    /// <summary>
    /// Disarms the guard immediately when intentional non-motion input (such as
    /// a key press or mouse click) is observed. Returns <c>true</c> if the guard
    /// was active.
    /// </summary>
    internal bool OnIntentionalInput()
    {
        if (State == WakeGuardState.Idle)
        {
            return false;
        }

        Reset();
        return true;
    }

    /// <summary>
    /// Evaluates one poll tick with the cursor movement distance since the
    /// previous tick and the current timestamp.
    /// </summary>
    internal WakeDecision Evaluate(int moveDistancePx, long nowMs)
    {
        switch (State)
        {
            case WakeGuardState.ArmedPendingOff:
                if (nowMs - _armedAtMs >= OffConfirmTimeoutMs)
                {
                    Reset();
                    return WakeDecision.DisarmOffTimeout;
                }

                return WakeDecision.None;

            case WakeGuardState.Verifying:
                // Check movement first so a delayed tick arriving with active
                // movement never falsely triggers a re-off.
                if (moveDistancePx >= MinMoveStepPx)
                {
                    if (!_hasMoved || nowMs - _lastMoveMs > MovementGapMs)
                    {
                        _hasMoved = true;
                        _moveStartMs = nowMs;
                        _lastMoveMs = nowMs;
                    }
                    else
                    {
                        _lastMoveMs = nowMs;
                        if (nowMs - _moveStartMs >= _wakeHoldMs)
                        {
                            Reset();
                            return WakeDecision.ConfirmWake;
                        }
                    }

                    return WakeDecision.None;
                }

                if (nowMs - _lastMoveMs >= MovementGapMs)
                {
                    _rapidReOffCount = _rapidReOffCount > 0 && nowMs - _lastReOffMs <= RapidCycleWindowMs
                        ? _rapidReOffCount + 1
                        : 1;
                    _lastReOffMs = nowMs;

                    if (_rapidReOffCount > MaxRapidReOffs)
                    {
                        Reset();
                        return WakeDecision.DisarmRapidLoop;
                    }

                    State = WakeGuardState.ArmedPendingOff;
                    _armedAtMs = nowMs;
                    _hasMoved = false;
                    _moveStartMs = 0;
                    _lastMoveMs = 0;
                    return WakeDecision.ReTurnOff;
                }

                return WakeDecision.None;

            default:
                return WakeDecision.None;
        }
    }

    /// <summary>Forgets all state and returns to <see cref="WakeGuardState.Idle"/>.</summary>
    internal void Reset()
    {
        State = WakeGuardState.Idle;
        _armedAtMs = 0;
        _hasMoved = false;
        _moveStartMs = 0;
        _lastMoveMs = 0;
        _rapidReOffCount = 0;
        _lastReOffMs = 0;
    }
}
