using System;
using System.IO;
using System.Linq;

namespace KeyboardTyper.Checks;

internal static class SettingsChecks
{
    internal static void Run()
    {
        string dir = Path.Combine(Path.GetTempPath(), "InputToolbox-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            PowerGuard.ReleaseAll();
            for (int i = 0; i < 100; i++)
            {
                PowerGuard.Acquire(keepScreenOn: false);
                PowerGuard.Release();
            }
            Check(PowerGuard.Count == 0, "Power guard reference count leaked.");
            var defaults = AppSettings.Load(dir);
            Check(defaults.StallSeconds == 60 && defaults.MaxConcurrentRuns == 8 &&
                defaults.HistoryLimit == 200 && defaults.AutoArmTriggers, "Default settings changed.");
            File.WriteAllText(Path.Combine(dir, "settings.json"),
                """{"StallSeconds":0,"MaxConcurrentRuns":999,"HistoryLimit":1,"DriftCheckSeconds":999}""");
            var clamped = AppSettings.Load(dir);
            Check(clamped.StallSeconds == 10 && clamped.MaxConcurrentRuns == 16 &&
                clamped.HistoryLimit == 20 && clamped.DriftCheckSeconds == 300, "Settings were not clamped.");
            File.WriteAllText(Path.Combine(dir, "settings.json"), "{broken");
            var damaged = AppSettings.Load(dir);
            Check(damaged.StallSeconds == 60 && damaged.MaxConcurrentRuns == 8, "Damaged settings did not recover.");
            var saved = new AppSettings { StallSeconds = 42, MaxConcurrentRuns = 3, ActionLog = false };
            Check(saved.Save(dir), "Settings save failed.");
            var roundTrip = AppSettings.Load(dir);
            Check(roundTrip.StallSeconds == 42 && roundTrip.MaxConcurrentRuns == 3 && !roundTrip.ActionLog,
                "Settings round trip changed values.");
            Console.WriteLine("M2-5 settings defaults, clamp, damaged-file recovery and round trip passed.");
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
