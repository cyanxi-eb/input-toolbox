using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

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
            int worker = PowerGuard.WorkerThreadId;
            Check(worker != 0, "Power guard worker thread did not start.");
            var threads = new List<int>();
            Task.Run(() =>
            {
                for (int i = 0; i < 5; i++)
                {
                    PowerGuard.Acquire(keepScreenOn: true);
                    threads.Add(PowerGuard.LastThreadId);
                }
            }).Wait();
            for (int i = 0; i < 5; i++)
            {
                PowerGuard.Release();
                threads.Add(PowerGuard.LastThreadId);
            }
            Check(threads.All(thread => thread == worker) && PowerGuard.Count == 0,
                "Acquire/Release did not stay on the power guard worker thread.");
            Task.Run(() => PowerGuard.Acquire(keepScreenOn: false)).Wait();
            Check(PowerGuard.Count == 1, "Cross-thread acquire did not count the run.");
            PowerGuard.ReleaseAll();
            Check(PowerGuard.Count == 0 && PowerGuard.LastThreadId == worker,
                "ReleaseAll did not run on the power guard worker thread.");
            PowerGuard.Acquire(preventSleep: true, keepScreenOn: false);
            Check((PowerGuard.LastFlags & 1) != 0 && (PowerGuard.LastFlags & 2) == 0,
                "Prevent-sleep flags were not applied to a running run.");
            PowerGuard.Reapply(preventSleep: false, keepScreenOn: false);
            Check((PowerGuard.LastFlags & 3) == 0, "Disabling sleep prevention did not take effect immediately.");
            PowerGuard.Reapply(preventSleep: true, keepScreenOn: true);
            Check((PowerGuard.LastFlags & 3) == 3, "Reapply did not add display-required for a running run.");
            Check(PowerGuard.LastThreadId == worker, "Reapply did not run on the power guard worker thread.");
            PowerGuard.ReleaseAll();
            Check(PowerGuard.Count == 0 && PowerGuard.LastThreadId == worker,
                "Power guard cleanup after reapply failed.");
            var defaults = AppSettings.Load(dir);
            Check(defaults.StallSeconds == 60 && defaults.MaxConcurrentRuns == 8 &&
                defaults.HistoryLimit == 200 && defaults.AutoArmTriggers, "Default settings changed.");
            File.WriteAllText(Path.Combine(dir, "settings.json"),
                """{"StallSeconds":0,"MaxConcurrentRuns":999,"HistoryLimit":1}""");
            var clamped = AppSettings.Load(dir);
            Check(clamped.StallSeconds == 10 && clamped.MaxConcurrentRuns == 16 &&
                clamped.HistoryLimit == 20, "Settings were not clamped.");
            File.WriteAllText(Path.Combine(dir, "settings.json"),
                """{"StallSeconds":42,"DriftCheckSeconds":30,"EmergencyKey":"Ctrl+Alt+Q"}""");
            var upgraded = AppSettings.Load(dir);
            Check(upgraded.StallSeconds == 42, "Legacy settings with removed fields lost their values.");
            File.WriteAllText(Path.Combine(dir, "settings.json"), "{broken");
            var damaged = AppSettings.Load(dir);
            Check(damaged.StallSeconds == 60 && damaged.MaxConcurrentRuns == 8, "Damaged settings did not recover.");
            var saved = new AppSettings { StallSeconds = 42, MaxConcurrentRuns = 3, ActionLog = false };
            Check(saved.Save(dir), "Settings save failed.");
            var roundTrip = AppSettings.Load(dir);
            Check(roundTrip.StallSeconds == 42 && roundTrip.MaxConcurrentRuns == 3 && !roundTrip.ActionLog,
                "Settings round trip changed values.");
            CheckSettingsDefaults();
            Console.WriteLine("M2-5 settings defaults, clamp, damaged-file recovery and round trip passed.");
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }

    private static void CheckSettingsDefaults()
    {
        var original = AppSettings.Current;
        try
        {
            Check(AppSettings.TryApply(new AppSettings { HistoryLimit = 73, StallSeconds = 42, MaxConcurrentRuns = 3 }),
                "The settings page fixture could not save its non-default values.");
            int applications = 0;
            using var page = new SettingsPage(() => applications++, _ => { });
            var label = (System.Windows.Forms.Label)typeof(SettingsPage).GetField("dataLimits",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(page)!;
            Check(RunLog.RecentLimit == 100 && label.Text.Contains("100") && label.Text.Contains("73"),
                "Settings did not distinguish recent event lines from run history.");
            Check(page.RestoreDefaults(confirm: false) && applications == 1 && File.Exists(AppSettings.SettingsPath),
                "Restoring defaults did not save and apply settings in one operation.");
            var saved = AppSettings.Load();
            Check(AppSettings.Current.HistoryLimit == 200 && saved.HistoryLimit == 200 &&
                saved.StallSeconds == 60 && saved.MaxConcurrentRuns == 8 && label.Text.Contains("200"),
                "Restored settings or the data page did not reflect the defaults.");
            Console.WriteLine("Settings defaults: saved and applied; event limit 100, history limit 200");
        }
        finally { Check(AppSettings.TryApply(original), "Could not restore isolated settings."); }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
