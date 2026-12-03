using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;

namespace KeyboardTyper;

internal sealed class MacroLane(IReadOnlyList<MacroStep> steps, ClockSettings timing, long startedAt,
    MacroLane? parent = null) : IDisposable
{
    internal readonly long StartedAt = startedAt;
    internal readonly StepCursor Cursor = new(steps);
    internal readonly IReadOnlyList<MacroStep> Steps = steps;
    internal readonly MacroClock Clock = new(timing, startedAt);
    internal readonly Guid Owner = Guid.NewGuid();
    internal readonly Guid GestureOwner = Guid.NewGuid();
    internal readonly MacroLane? Parent = parent;
    internal MacroStep? Parallel;
    internal bool Done;

    internal bool PendingRelease;
    internal int Segment;
    internal long ScheduleIndex;
    internal double ScheduleOrigin;
    internal double GestureDue, MotionOrigin;
    internal long HostWaitUntil, NextMove;
    internal Point MotionStart;
    internal IntPtr StepFocus;
    internal int Offset;
    internal bool CursorMoved;
    internal long SendAt;
    internal long PaceOrigin;
    internal long? ModifiersBlockedSince;
    internal bool WaitScheduled, WaitingOnCounter;
    internal double MaxLate;
    internal long PendingSince;
    internal long NextReport;
    internal int LastReportedStep = -1;
    internal Process? Launch;
    internal IntPtr LaunchParent;
    internal bool LaunchActivationAttempted;
    internal Task<string>? Ai;
    internal string? StepText;

    private bool UsesCounter(MacroStep step) => timing.Kind == ClockKind.CounterFile && step.Unit == TimeUnit.Clock;
    internal bool UsesCounterTime(MacroStep step) => UsesCounter(step) &&
        (step.Duration > 0 || step.Hold > 0 || (step.Repeat > 1 && step.Interval > 0));

    internal double Position(MacroStep step, long now) => UsesCounter(step) ? Clock.Position : now;
    internal double Delay(MacroStep step, int value) => UsesCounter(step) ? value : timing.ToMilliseconds(value, step.Unit);

    public void Dispose()
    {
        Launch?.Dispose();
        if (Ai is Task<string> ai)
            _ = ai.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
    }
}
