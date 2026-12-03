using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Windows.Forms;

namespace KeyboardTyper.Checks;

internal static class LaneChecks
{
    private sealed class Desktop : MacroRuntimeManager.Desktop
    {
        internal static readonly IntPtr Window = new(123);
        internal override InputTarget TargetFromWindow(IntPtr window) => new(window, uint.MaxValue);
        internal override IntPtr ForegroundWindow() => Window;
        internal override IntPtr FocusedControl(InputTarget target) => target.Window;
        internal override bool IsDesktopSwitcher(IntPtr window) => false;
        internal override bool IsOnScreen(Point point) => true;
        internal override bool IsDown(Keys key) => false;
    }

    internal static void Run()
    {
        CheckValidationAndJson();

        var paced = new MacroLane([new MacroStep { Kind = ActionKind.Click }],
            new ClockSettings { Kind = ClockKind.Milliseconds }, 0);
        MacroRuntimeManager.AdvanceSendAt(paced, 1000, 200);
        Check(paced.SendAt == 1200, "The first send deadline did not use one interval.");
        MacroRuntimeManager.AdvanceSendAt(paced, 1201, 200);
        Check(paced.SendAt == 1400, "The next send deadline did not stay on the cadence grid.");
        MacroRuntimeManager.AdvanceSendAt(paced, 1850, 200);
        Check(paced.SendAt == 2000 && paced.SendAt > 1850,
            "A missed cadence slot was replayed instead of skipped.");

        long now = 0;
        var events = new List<(long At, string Input)>();
        var desktop = new Desktop();
        bool rejectClick = false;
        using var broker = new InputBroker((key, down) =>
        {
            events.Add((now, $"{key}:{down}"));
            return true;
        }, milliseconds: () => now, click: (_, button) =>
        {
            if (rejectClick)
                return false;
            events.Add((now, $"{button}:click"));
            return true;
        });
        using var runtime = new MacroRuntimeManager(broker, autoStart: false, desktop, milliseconds: () => now);
        string? outcome = null;
        var progress = new List<int>();
        runtime.Completed += (_, state, _) => outcome = state;
        runtime.ProgressChanged += (_, step, _) => progress.Add(step);

        void Start(MacroRecipe macro)
        {
            outcome = null;
            events.Clear();
            progress.Clear();
            Check(runtime.Start(desktop.TargetFromWindow(Desktop.Window), IntPtr.Zero, Keys.None, macro, false) is null,
                "Macro failed to start.");
            runtime.TickAll(); // The root expands the group.
            runtime.TickAll(); // The next scheduler pass advances the new tracks.
        }
        void At(long time)
        {
            now = time;
            runtime.TickAll();
        }

        var scenario = Recipe(Group([Down(Keys.W), Wait(1200)], [Wait(200), Click()]), Down(Keys.E));
        void CheckTimeline(MacroRecipe macro, long start)
        {
            now = start;
            Start(macro);
            At(start + 1);
            At(start + 199);
            Check(events.SequenceEqual(new[] { (start, "W:True") }), "Click happened before its own deadline.");
            At(start + 200);
            Check(runtime.IsRunning && events.Last() == (start + 200, "Left:click"), "Click waited for W to finish.");
            At(start + 1199);
            Check(broker.HoldsKey(Keys.W) && progress.All(step => step == 0), "The root advanced before the longest track.");
            At(start + 1200);
            Check(runtime.IsRunning && !broker.HoldsKey(Keys.W), "The long track did not release at its deadline.");
            At(start + 1201);
            Check(!runtime.IsRunning && outcome == "succeeded" && progress.Last() == 1 &&
                events.SequenceEqual(new[] { (start, "W:True"), (start + 200, "Left:click"),
                    (start + 1200, "W:False"), (start + 1201, "E:True"), (start + 1201, "E:False") }),
                "Timeline or root continuation did not match.");
        }
        CheckTimeline(scenario, 0);
        CheckTimeline(MacroCode.ReadMacro(MacroCode.Write(scenario)), 2000);

        now = 4000;
        Start(Recipe(Group([Wait(100)], [Wait(1000), Down(Keys.E)])));
        At(4150);
        Check(runtime.IsRunning && events.Count == 0 && progress.All(step => step == 0),
            "The short wait advanced the long track or ended the group.");
        At(4999);
        Check(events.Count == 0, "The long track ran early.");
        At(5000);
        Check(outcome == "succeeded" && events.SequenceEqual(new[] { (5000L, "E:True"), (5000L, "E:False") }),
            "The long track did not finish independently.");

        var held = Recipe(Group([Down(Keys.W), Wait(20_000)], [Down(Keys.E), Wait(20_000)]));
        now = 6000;
        Start(held);
        Check(runtime.StopRun(held.Id) && outcome == "cancelled" &&
            events.Select(entry => entry.Input).SequenceEqual(new[] { "W:True", "E:True", "W:False", "E:False" }),
            "StopRun did not release both active tracks.");

        now = 7000;
        Start(Recipe(Group([Down(Keys.W), Wait(5000)], [Down(Keys.W), Wait(5000)])));
        Check(events.Count == 1 && broker.HoldsKey(Keys.W), "Two tracks re-injected the same physical key.");
        runtime.StopAll();
        Check(events.Count == 2 && events.Last().Input == "W:False", "StopAll did not release the shared key exactly once.");

        var twoClicks = Recipe(Group([Click()], [Click()]));
        twoClicks.LockTarget = false;
        Start(twoClicks);
        Check(outcome == "succeeded" && events.Count == 2 && events.All(entry => entry.Input == "Left:click") &&
            events[0].At == events[1].At, "Same-tick clicks on different tracks did not both execute.");

        var loop = Recipe(new MacroStep { Kind = ActionKind.LoopStart, Repetitions = 2 },
            Group([Down(Keys.W)], [Wait(1)]), new MacroStep { Kind = ActionKind.LoopEnd });
        Start(loop);
        At(7001); // First join.
        At(7002); // Loop repeats and expands the group again.
        At(7003); // Second group starts.
        At(7004); // Second join.
        At(7005); // Loop ends at the root.
        Check(outcome == "succeeded" && events.Select(entry => entry.Input)
            .SequenceEqual(new[] { "W:True", "W:False", "W:True", "W:False" }),
            "A repeated parallel group reused completed tracks or left input held.");

        rejectClick = true;
        now = 8000;
        Start(Recipe(Group([Down(Keys.W), Wait(5000)], [Click()])));
        Check(outcome == "failed" && !runtime.IsRunning &&
            events.Select(entry => entry.Input).SequenceEqual(new[] { "W:True", "W:False" }),
            "A failed click did not stop and release the other track.");
        rejectClick = false;

        now = 9000;
        Start(held);
        At(9001);
        for (long tick = 10_000; tick < 29_000; tick += 1000)
        {
            At(tick);
            broker.InspectHolds();
            Check(runtime.IsRunning && broker.HoldsKey(Keys.W) && broker.HoldsKey(Keys.E),
                "A live child hold expired before the 20-second wait.");
        }
        At(29_000);
        Check(outcome == "succeeded" && !broker.HoldsKey(Keys.W) && !broker.HoldsKey(Keys.E),
            "The joined tracks did not release after 20 seconds.");

        Console.WriteLine("M2-2 lane timeline, join, stop, fault cleanup, watchdog, validation and JSON checks passed.");
    }

    private static void CheckValidationAndJson()
    {
        Check((int)ActionKind.Drag == 14 && (int)ActionKind.Parallel == 15, "Persisted action numbers changed.");
        foreach (var (group, reason) in new[]
        {
            (Group(), "2–8"), (Group(Enumerable.Range(0, 9).Select(_ => new[] { Wait(1) }).ToArray()), "2–8"),
            (Group([], [Wait(1)]), "1–200"), (Group([Group([Wait(1)], [Wait(1)])], [Wait(1)]), "嵌套"),
            (Group([new MacroStep { Kind = ActionKind.Launch, Executable = @"C:\Windows\notepad.exe" }], [Wait(1)]), "打开应用"),
            (Group([new MacroStep { Kind = ActionKind.Ai, Variable = "v", Model = "test", Prompt = "test" }], [Wait(1)]), "AI"),
            (Group([new MacroStep { Kind = ActionKind.LoopStart, Repetitions = 2 }], [Wait(1)]), "循环"),
        })
        {
            string? message = Recipe(Wait(1), group).Validate();
            Check(message?.Contains("第 2 步") == true && message.Contains(reason), "Missing validation detail for " + reason);
        }
        var recipe = Recipe(Group([Wait(30)], [Down(Keys.W), Wait(40)], [Click()]));
        string code = MacroCode.Write(recipe);
        Check(MacroCode.Write(MacroCode.ReadMacro(code)) == code, "Macro code lost a track or changed its actions.");
        var serializer = new DataContractJsonSerializer(typeof(MacroRecipe));
        using var stream = new MemoryStream();
        serializer.WriteObject(stream, recipe);
        stream.Position = 0;
        Check(MacroCode.Write((MacroRecipe)serializer.ReadObject(stream)!) == code, "Workspace format lost the tracks.");
        var unrelated = MacroCode.ReadMacro("""{"version":2,"macro":{"name":"old","steps":[{"type":"Wait","duration":10,"lanes":[[{"type":"Unknown"}]]}]}}""");
        Check(unrelated.Steps[0].Lanes == null, "A non-parallel action interpreted unrelated track data.");
        try
        {
            MacroCode.ReadMacro("""{"version":2,"macro":{"name":"bad","steps":[{"type":"Wait","duration":1},{"type":"Parallel","lanes":[[{"type":"Parallel"}],[{"type":"Wait","duration":1}]]}]}}""");
            throw new InvalidOperationException("Macro code accepted a nested group.");
        }
        catch (FormatException error) when (error.Message.Contains("第 2 步") && error.Message.Contains("第 1 轨")
            && error.Message.Contains("嵌套")) { }
        foreach (int version in new[] { 1, 2 })
        {
            string old = "{\"version\":" + version + ",\"macro\":{\"name\":\"old\",\"steps\":[{\"type\":\"Wait\",\"duration\":10}]}}";
            var reopened = MacroCode.ReadMacro(old);
            Check(reopened.Steps.Single().Duration == 10 && reopened.Steps[0].Lanes == null &&
                !MacroCode.Write(reopened).Contains("\"lanes\""), "Legacy macro gained lanes or lost its timing.");
        }
    }

    private static MacroRecipe Recipe(params MacroStep[] steps) =>
        new() { Name = "lane check", Steps = steps.ToList(), LockTarget = true };
    private static MacroStep Group(params MacroStep[][] lanes) =>
        new() { Kind = ActionKind.Parallel, Lanes = lanes.Select(lane => lane.ToList()).ToList() };
    private static MacroStep Click() => new() { Kind = ActionKind.Click, X = 10, Y = 10 };
    private static MacroStep Down(Keys key) => new() { Kind = ActionKind.KeyDown, Key = key };
    private static MacroStep Wait(int milliseconds) => new() { Kind = ActionKind.Wait, Milliseconds = milliseconds };

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
