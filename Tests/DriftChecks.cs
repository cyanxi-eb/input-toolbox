using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper.Checks;

internal static class DriftChecks
{
    internal static void Run()
    {
        var clock = new MacroClock(new ClockSettings(), 0, 30_000);
        clock.Tick(0, utcNow: new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        clock.Tick(10_000, utcNow: new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(10));
        Check(clock.Error == null, "Normal tick reported a stall.");
        clock.Tick(100_000, utcNow: new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(100));
        Check(clock.Error != null && clock.StallStopped, "Synchronized long gap did not stop.");
        var resume = new MacroClock(new ClockSettings(), 0, 30_000);
        resume.Tick(0, utcNow: new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        resume.Tick(40_000, utcNow: new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(90));
        Check(resume.Error == null && resume.Resumed, "Sleep-like gap did not resume.");
        Check(resume.LastSleepMs == 50000, "Sleep duration was not recorded.");
        Console.WriteLine("M2-5 stall stop, sleep resume and clock boundary checks passed.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
