using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class MacroRun(MacroRecipe macro, InputTarget target, IntPtr toolbox, Keys triggerKey, bool pinFocus,
    IntPtr focus, bool locked, bool strict, DateTime wallStartedAt, Func<long>? milliseconds = null) : IDisposable
{
    internal readonly bool Strict = strict;
    internal readonly string Name = macro.Name;
    internal readonly Guid Id = macro.Id;
    internal readonly Guid RunId = Guid.NewGuid();
    internal readonly int StepCount = macro.Steps.Count;
    internal readonly IntPtr Toolbox = toolbox;
    internal readonly Keys TriggerKey = triggerKey;
    internal readonly bool PinFocus = pinFocus;
    internal readonly Stopwatch Host = Stopwatch.StartNew();
    private readonly long startedAt = milliseconds?.Invoke() ?? 0;
    private DateTime previousWall = wallStartedAt;
    private long previousRaw, paused;
    internal int ResumeGeneration;
    private long RawElapsed() => milliseconds is null ? Host.ElapsedMilliseconds : milliseconds() - startedAt;
    internal long Elapsed() => RawElapsed() - paused;
    internal (long Now, long SleepMs) SampleTime(DateTime wall, bool powerResumed)
    {
        long raw = RawElapsed();
        long gap = raw - previousRaw;
        double extraWallMs = (wall - previousWall).TotalMilliseconds - gap;
        previousRaw = raw;
        previousWall = wall;
        long inferredSleepMs = extraWallMs > 5000 ? (long)extraWallMs : 0;
        if (!powerResumed && inferredSleepMs == 0)
            return (raw - paused, 0);
        paused += Math.Max(0, gap);
        return (raw - paused, inferredSleepMs);
    }
    internal readonly MacroLane Root = new(macro.Steps, macro.Timing ?? new(), 0);
    internal readonly List<MacroLane> Lanes = [];
    internal long? CounterSample;
    internal double MaxLate;
    internal long? LastDriftReport;
    internal long SkippedRepeats;
    internal readonly ClockSettings Timing = macro.Timing ?? new();
    internal readonly int StepInterval = macro.Timing?.Kind switch
    {
        ClockKind.CounterFile => 12,
        ClockKind.Frames or ClockKind.Ticks => (int)Math.Max(5, Math.Min(65, Math.Round(1000 / macro.Timing.Rate))),
        _ => 65,
    };
    internal readonly CounterFile? Counter = macro.Timing is { Kind: ClockKind.CounterFile } timing
        ? new CounterFile(timing.CounterPath!) : null;
    internal readonly CancellationTokenSource Cancel = new();
    internal readonly Dictionary<string, string> Variables = new(StringComparer.Ordinal);
    internal InputTarget Target = target;
    internal bool Locked = locked;
    internal IntPtr Focus = focus;
    internal int ForegroundChanges;

    public void Dispose()
    {
        Cancel.Cancel();
        Cancel.Dispose();
        Counter?.Dispose();
        foreach (var lane in Lanes)
            lane.Dispose();
    }
}
