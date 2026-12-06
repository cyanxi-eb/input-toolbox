using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace KeyboardTyper;

internal sealed class StepCursor(IReadOnlyList<MacroStep> steps)
{
    private readonly Stack<(int Start, int Remaining)> loops = new();

    internal int Index { get; private set; }
    internal long Completed { get; private set; }
    internal bool Done => Index == steps.Count;
    internal MacroStep Current => steps[Index];
    internal MacroStep? Next => Index + 1 < steps.Count ? steps[Index + 1] : null;

    internal void Advance()
    {
        Completed++;
        switch (Current.Kind)
        {
            case ActionKind.LoopStart:
                loops.Push((Index, Current.Repetitions));
                break;
            case ActionKind.LoopEnd:
                var (start, remaining) = loops.Pop();
                if (remaining > 1)
                {
                    loops.Push((start, remaining - 1));
                    Index = start + 1;
                    return;
                }
                break;
        }
        Index++;
    }
}

internal sealed class MacroClock(ClockSettings settings, long startedAt, int stallMs = 2000)
{
    private const int CounterTimeout = 3500;
    private readonly int maxHeartbeatGap = stallMs;
    private DateTime previousWall = DateTime.UtcNow;
    internal bool Resumed { get; private set; }
    internal int HeartbeatLimitMs => maxHeartbeatGap;
    internal long LastHeartbeatGap { get; private set; }
    internal long LastSleepMs { get; private set; }
    internal bool StallStopped { get; private set; }
    private readonly long start = startedAt;
    private long previousHeartbeat = startedAt;
    private long counterChangedAt = startedAt;
    private long? lastCounter;
    private long? counterOrigin;
    internal double Due { get; private set; }
    internal double Position { get; private set; }
    internal bool Ready { get; private set; }
    internal string? Error { get; private set; }
    internal double LateBy => Math.Max(0, Position - Due);

    internal void Wait(double units)
    {
        // Recover bounded polling jitter without consuming the wait after a slow action.
        double window = settings.Kind == ClockKind.CounterFile ? 1 : settings.PerSecond * 0.010;
        Due = Math.Max(Due, Position - Math.Min(window, units * 0.1)) + units;
    }
    internal void Rebase() => Due = Position;

    internal void Tick(long now, long? sample = null, bool requireCounter = true, DateTime? utcNow = null,
        bool resumed = false)
    {
        long qpcGap = now - previousHeartbeat;
        LastHeartbeatGap = qpcGap;
        if (utcNow is DateTime wall)
        {
            double wallGap = (wall - previousWall).TotalMilliseconds;
            resumed |= qpcGap > maxHeartbeatGap && wallGap - qpcGap > 5000;
            LastSleepMs = resumed ? (long)Math.Max(0, wallGap - qpcGap) : 0;
            previousWall = wall;
        }
        Resumed = resumed;
        if (qpcGap > maxHeartbeatGap)
        {
            if (!resumed)
            {
                StallStopped = true;
                Error = $"调度 {maxHeartbeatGap / 1000} 秒无响应，宏已停止。";
                return;
            }
            previousHeartbeat = now;
            Due = Position;
        }
        previousHeartbeat = now;

        if (settings.Kind != ClockKind.CounterFile)
        {
            Position = (now - start) * (settings.PerSecond / 1000);
            Ready = true;
            return;
        }

        if (sample is long counter)
        {
            if (counter < lastCounter)
            {
                Error = "外部时钟计数回退，宏已停止。";
                return;
            }
            if (counter != lastCounter)
                counterChangedAt = now;
            lastCounter = counter;
            // Subtract as integers to retain resolution for large external counters.
            if (counterOrigin is null)
                counterOrigin = counter;
            if (resumed && lastCounter is long)
                counterOrigin = counter - (long)Position;
            Position = counter - counterOrigin.Value;
            Ready = true;
        }

        if (!requireCounter || resumed)
            counterChangedAt = now;
        else if (now - counterChangedAt >= CounterTimeout)
            Error = "外部时钟不可读或计数停滞，宏已停止。";
    }
}

internal sealed class CounterFile : IDisposable
{
    private readonly string path;
    private readonly Timer timer;
    private object? latest;
    private int reading;

    internal CounterFile(string path)
    {
        this.path = path;
        timer = new Timer(_ => Poll(), null, 0, 250);
    }

    internal long? Latest => Volatile.Read(ref latest) is long count ? count : null;

    private void Poll()
    {
        if (Interlocked.Exchange(ref reading, 1) == 1)
            return;
        try
        {
            if (ReadCount() is long value)
                Volatile.Write(ref latest, value);
        }
        finally
        {
            Volatile.Write(ref reading, 0);
        }
    }

    public void Dispose() => timer.Dispose();

    private long? ReadCount()
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[33];
            int count = stream.Read(buffer, 0, buffer.Length);
            if (count is 0 or 33)
                return null;
            string text = Encoding.UTF8.GetString(buffer, 0, count).Trim('\uFEFF', ' ', '\r', '\n', '\t');
            return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long result) ? result : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }
}
