using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class MacroRun(MacroRecipe macro, InputTarget target, IntPtr toolbox, Keys triggerKey, bool pinFocus,
    IntPtr focus, bool locked, bool strict) : IDisposable
{
    private bool UsesCounter(MacroStep step) => Timing.Kind == ClockKind.CounterFile && step.Unit == TimeUnit.Clock;
    internal bool UsesCounterTime(MacroStep step) => UsesCounter(step) &&
        (step.Duration > 0 || step.Hold > 0 || (step.Repeat > 1 && step.Interval > 0));

    internal double Position(MacroStep step) => UsesCounter(step) ? Clock.Position : Host.ElapsedMilliseconds;
    internal double Delay(MacroStep step, int value) => UsesCounter(step) ? value : Timing.ToMilliseconds(value, step.Unit);

    internal readonly Guid Owner = Guid.NewGuid();
    internal readonly Guid GestureOwner = Guid.NewGuid();
    internal readonly bool Strict = strict;
    internal bool PendingRelease;
    internal int Iteration, Segment;
    internal double GestureDue, MotionOrigin;
    internal long HostWaitUntil, NextMove;
    internal Point MotionStart;
    internal readonly string Name = macro.Name;
    internal readonly Guid Id = macro.Id;
    internal readonly int StepCount = macro.Steps.Count;
    internal readonly StepCursor Cursor = new(macro.Steps);
    internal readonly IntPtr Toolbox = toolbox;
    internal readonly Keys TriggerKey = triggerKey;
    internal readonly bool PinFocus = pinFocus;
    internal readonly Stopwatch Host = Stopwatch.StartNew();
    internal readonly ClockSettings Timing = macro.Timing ?? new();
    internal readonly int StepInterval = macro.Timing?.Kind switch
    {
        ClockKind.CounterFile => 12,
        ClockKind.Frames or ClockKind.Ticks => (int)Math.Max(5, Math.Min(65, Math.Round(1000 / macro.Timing.Rate))),
        _ => 65,
    };
    internal readonly MacroClock Clock = new(macro.Timing ?? new(), 0);
    internal readonly CounterFile? Counter = macro.Timing is { Kind: ClockKind.CounterFile } timing
        ? new CounterFile(timing.CounterPath!) : null;
    internal readonly CancellationTokenSource Cancel = new();
    internal readonly Dictionary<string, string> Variables = new(StringComparer.Ordinal);
    internal InputTarget Target = target;
    internal bool Locked = locked;
    internal IntPtr Focus = focus;
    internal IntPtr StepFocus;
    internal int ForegroundChanges;
    internal int Offset;
    internal bool CursorMoved;
    internal long SendAt;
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

    public void Dispose()
    {
        Cancel.Cancel();
        Cancel.Dispose();
        Launch?.Dispose();
        if (Ai is Task<string> ai)
            _ = ai.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
    }
}
