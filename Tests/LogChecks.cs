using System;
using System.Linq;

namespace KeyboardTyper.Checks;

internal static class LogChecks
{
    internal static void Run()
    {
        RunLog.Write("RunStart", "synthetic macro");
        RunLog.Write("RunStop", "succeeded");
        var lines = RunLog.RecentLines;
        Check(lines.Any(line => line.Contains("	RunStart	")) &&
            lines.Any(line => line.Contains("	RunStop	")) &&
            !lines.Any(line => line.Contains("typed-secret")), "Run log event whitelist failed.");
        Console.WriteLine("M2-5 action-level event log checks passed.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
