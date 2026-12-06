using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace KeyboardTyper.Checks;

internal static class SchedulerChecks
{
    private sealed class Desktop : MacroRuntimeManager.Desktop
    {
        internal static readonly IntPtr First = new(101);
        internal static readonly IntPtr Second = new(102);
        internal IntPtr Foreground = First;
        internal bool Escape;
        internal override IntPtr ForegroundWindow() => Foreground;
        internal override InputTarget TargetFromWindow(IntPtr window) => new(window, uint.MaxValue);
        internal override IntPtr FocusedControl(InputTarget target) => target.Window;
        internal override bool IsDesktopSwitcher(IntPtr window) => false;
        internal override bool IsDown(Keys key) => key == Keys.Escape && Escape;
    }

    internal static void Run()
    {
        CheckOverlappingKeysAndSideButton();
        var desktop = new Desktop();
        var keyEvents = new List<(Keys Key, bool Down)>();
        bool rejectB = false;
        bool throwC = false;
        bool rejectWRelease = false;
        long now = 0;
        double watchdogSeconds = Math.Max(5000, AppSettings.Current.StallSeconds * 1000 + 5000) / 1000.0;
        using var broker = new InputBroker((key, down) =>
        {
            if (down && key == Keys.B && rejectB)
                return false;
            if (!down && key == Keys.W && rejectWRelease)
                throw new InvalidOperationException("fixture release");
            if (down && key == Keys.C && throwC)
                throw new InvalidOperationException("fixture");
            keyEvents.Add((key, down));
            return true;
        }, milliseconds: () => now);
        using var runtime = new MacroRuntimeManager(broker, autoStart: false, desktop, milliseconds: () => now);
        var outcomes = new Dictionary<Guid, (string State, string Message)>();
        runtime.Completed += (id, state, message) => outcomes[id] = (state, message);

        string? Start(MacroRecipe macro, IntPtr? target = null) => runtime.Start(
            desktop.TargetFromWindow(target ?? desktop.Foreground), IntPtr.Zero, Keys.None, macro, pinFocus: false);
        void Started(MacroRecipe macro, IntPtr? target = null)
        {
            string? error = Start(macro, target);
            Check(error == null, error ?? "");
        }

        var waits = Enumerable.Range(1, 9).Select(i => Recipe($"等待 {i}", Wait(10000))).ToArray();
        foreach (var macro in waits.Take(8))
            Started(macro);
        Check(Start(waits[8])?.Contains("上限（8 个）") == true && runtime.RunningCount == 8 &&
            runtime.RunningMacroIds.SequenceEqual(waits.Take(8).Select(m => m.Id)), "Capacity or start order changed.");
        Check(runtime.StopRun(waits[2].Id) && !runtime.StopRun(waits[2].Id), "StopRun did not identify the requested macro.");
        Started(waits[8]);
        runtime.StopAll();
        Check(!runtime.IsRunning && outcomes.Count == 9, "StopAll did not end all runs.");

        var a = Recipe("A", Down(Keys.W), Wait(5000));
        var b = Recipe("B", Down(Keys.W), Wait(5000));
        Started(a);
        Check(Start(a)?.Contains("已在运行") == true, "Duplicate recipe ID was accepted.");
        runtime.TickAll();
        Started(b);
        runtime.TickAll();
        Check(keyEvents.SequenceEqual(new[] { (Keys.W, true) }), "A new run released or re-injected the shared key.");
        Check(runtime.StopRun(a.Id) && broker.HoldsKey(Keys.W) && keyEvents.Count == 1, "Stopping A released B's key.");
        Check(runtime.StopRun(b.Id) && keyEvents.SequenceEqual(new[] { (Keys.W, true), (Keys.W, false) }),
            "The final owner did not release the shared key exactly once.");

        keyEvents.Clear();
        var external = Guid.NewGuid();
        Check(broker.PressKey(external, Keys.W), "Could not seed an unrelated owner.");
        Started(a);
        Check(keyEvents.SequenceEqual(new[] { (Keys.W, true) }), "Start released an unrelated owner.");
        runtime.TickAll();
        runtime.StopAll();
        Check(runtime.RunningCount == 0 && broker.HoldsKey(Keys.W), "StopAll released a non-run owner.");
        broker.ReleaseOwner(external);

        keyEvents.Clear();
        var holdCtrl = Recipe("Ctrl", new MacroStep { Kind = ActionKind.KeyDown, Key = Keys.V, Modifiers = Modifiers.Ctrl }, Wait(5000));
        var copy = Recipe("Copy", new MacroStep { Kind = ActionKind.Keys, Key = Keys.C, Modifiers = Modifiers.Ctrl });
        Started(holdCtrl);
        Started(copy);
        runtime.TickAll();
        Check(outcomes[copy.Id].State == "succeeded" && keyEvents.SequenceEqual(new[]
        {
            (Keys.LControlKey, true), (Keys.V, true), (Keys.C, true), (Keys.C, false)
        }), "Shared Ctrl was blocked, injected again or released by the copy step.");
        Check(broker.HoldsKey(Keys.LControlKey) && broker.HoldsKey(Keys.V), "Copy released the other macro's chord.");
        desktop.Escape = true;
        runtime.TickAll();
        desktop.Escape = false;
        Check(!runtime.IsRunning && !broker.HoldsKey(Keys.LControlKey) && !broker.HoldsKey(Keys.V), "Esc did not clean up all runs.");

        keyEvents.Clear();
        var heldEsc = Recipe("Macro Esc", Down(Keys.Escape), Wait(100), new MacroStep { Kind = ActionKind.KeyUp, Key = Keys.Escape });
        Started(heldEsc);
        runtime.TickAll();
        desktop.Escape = true;
        runtime.TickAll();
        Check(runtime.IsRunning && broker.HoldsKey(Keys.Escape), "Macro-generated Esc stopped its own hold.");
        now += 100;
        runtime.TickAll();
        desktop.Escape = false;
        Check(outcomes[heldEsc.Id].State == "succeeded" && keyEvents.SequenceEqual(new[]
        {
            (Keys.Escape, true), (Keys.Escape, false),
        }), "Macro-generated Esc did not run through its release step.");

        keyEvents.Clear();
        var rejected = Recipe("Rejected", Down(Keys.B));
        var exception = Recipe("Exception", Down(Keys.C));
        rejectB = throwC = true;
        Started(rejected);
        Started(exception);
        Started(a);
        runtime.TickAll();
        Check(outcomes[rejected.Id].Message.Contains("Windows 输入失败") &&
            outcomes[exception.Id].Message == "宏内部错误。" && runtime.RunningMacroIds.SequenceEqual(new[] { a.Id }) &&
            broker.HoldsKey(Keys.W), "A failed injection or exception affected another run.");
        Check(runtime.EmergencyStop() == "已急停。" && !runtime.IsRunning && !broker.HoldsKey(Keys.W),
            "EmergencyStop left a run or an input held.");

        var other = Recipe("Other input", Down(Keys.E), Wait(5000));
        Started(a);
        Started(other);
        runtime.TickAll();
        rejectWRelease = true;
        Check(runtime.StopRun(a.Id) && outcomes[a.Id].State == "failed" &&
            runtime.RunningMacroIds.SequenceEqual(new[] { other.Id }) && broker.HoldsKey(Keys.E),
            "A release error affected another macro.");
        rejectWRelease = false;
        Check(runtime.EmergencyStop() == "已急停。" && !broker.HoldsKey(Keys.W) && !broker.HoldsKey(Keys.E),
            "EmergencyStop did not retry the rejected release.");

        // The first window's run is already holding W when the second window takes the foreground.
        Started(a);
        runtime.TickAll();
        desktop.Foreground = Desktop.Second;
        Started(b, Desktop.Second);
        runtime.TickAll();
        Check(outcomes[a.Id].Message.Contains("目标窗口已切换") &&
            runtime.RunningMacroIds.SequenceEqual(new[] { b.Id }) && broker.HoldsKey(Keys.W),
            "A foreground mismatch affected the run locked to the active window.");
        runtime.StopAll();
        Check(!runtime.IsRunning && !broker.HoldsKey(Keys.W), "StopAll did not release all run-owned input.");

        desktop.Foreground = Desktop.First;
        Started(a);
        runtime.TickAll();
        now += 65001;
        broker.InspectHolds();
        Started(b);
        runtime.TickAll();
        Check(outcomes[a.Id].Message.Contains($"{watchdogSeconds:0.###} 秒无响应") &&
            runtime.RunningMacroIds.SequenceEqual(new[] { b.Id }) && broker.HoldsKey(Keys.W),
            "A watchdog fault was lost or attributed to the wrong run.");
        runtime.StopAll();

        int savedMax = AppSettings.Current.MaxConcurrentRuns;
        try
        {
            var capped = Enumerable.Range(1, 5).Select(i => Recipe($"上限 {i}", Wait(10000))).ToArray();
            foreach (var macro in capped)
                Started(macro);
            Check(runtime.RunningCount == 5, "Could not fill the default concurrency limit.");
            AppSettings.Current.MaxConcurrentRuns = 3;
            runtime.ConfigureSettings();
            string? limitError = Start(Recipe("上限之外", Wait(10000)));
            Check(limitError?.Contains("上限（3 个）") == true && runtime.RunningCount == 5,
                "Changing the configured limit did not apply to existing runs.");
        }
        finally
        {
            AppSettings.Current.MaxConcurrentRuns = savedMax;
            runtime.ConfigureSettings();
            runtime.StopAll();
        }

        PowerGuard.ReleaseAll();
        Started(a);
        Check(PowerGuard.Count == 1 && PowerGuard.LastThreadId == PowerGuard.WorkerThreadId,
            "Starting a run did not acquire the power guard on its worker thread.");
        FromUiThread(() => runtime.StopRun(a.Id));
        Check(PowerGuard.Count == 0 && PowerGuard.LastThreadId == PowerGuard.WorkerThreadId,
            "Stopping a run from the UI thread did not release the power guard on its worker.");
        Started(a);
        Started(b);
        FromUiThread(runtime.StopAll);
        Check(PowerGuard.Count == 0 && PowerGuard.LastThreadId == PowerGuard.WorkerThreadId,
            "StopAll did not release the power guard on its worker thread.");
        Console.WriteLine("M2-1 scheduler capacity, ordering, shared input, individual stop, fault isolation and global stops passed.");
    }

    private static void CheckOverlappingKeysAndSideButton()
    {
        var desktop = new Desktop();
        var events = new List<(long Time, WindowsInput.Input Packet)>();
        long now = 0;
        using var broker = new InputBroker(sendBatch: inputs =>
        {
            events.AddRange(inputs.Select(input => (now, input)));
            return inputs.Length;
        }, milliseconds: () => now);
        using var runtime = new MacroRuntimeManager(broker, autoStart: false, desktop, milliseconds: () => now);
        static MacroStep Up(Keys key) => new() { Kind = ActionKind.KeyUp, Key = key };
        var macro = Recipe("Overlapping keys", Down(Keys.E), Down(Keys.F), Wait(50), Down(Keys.O), Wait(50),
            Up(Keys.O), new MacroStep { Kind = ActionKind.Click, Button = ClickButton.XButton2,
                Coordinate = ClickCoordinate.CurrentPosition, Hold = 50 }, Up(Keys.E), Up(Keys.F));
        macro.Timing = new ClockSettings { Kind = ClockKind.Frames, Rate = 60 };
        string? result = null;
        runtime.Completed += (_, state, _) => result = state;
        Check(runtime.Start(desktop.TargetFromWindow(desktop.Foreground), IntPtr.Zero, Keys.None, macro, pinFocus: false) == null,
            "Could not start overlap fixture.");
        for (now = 0; now <= 1000 && runtime.IsRunning; now++)
            runtime.TickAll();

        Check(result == "succeeded" && events.Count == 8, $"Replay finished as {result ?? "still running"} with {events.Count} input packets.");
        var keys = events.Where(entry => entry.Packet.Type == 1).ToArray();
        var mouse = events.Where(entry => entry.Packet.Type == 0).ToArray();
        Check(keys.Length == 6 && mouse.Length == 2, "The current-position side button emitted a cursor move.");
        foreach (var (down, up) in new[] { (0, 4), (1, 5), (2, 3) })
        {
            var pressed = keys[down].Packet.Data.Keyboard;
            var released = keys[up].Packet.Data.Keyboard;
            Check(pressed.Scan != 0 && pressed.Flags == 8 && released.Scan == pressed.Scan && released.Flags == 10,
                "Replay did not keep the same scan code for the key-down and key-up.");
        }
        Check(keys[0].Time == keys[1].Time && keys[2].Time >= keys[1].Time + 50 &&
            keys[3].Time >= keys[2].Time + 49 && keys[4].Time >= mouse[1].Time && keys[5].Time == keys[4].Time &&
            mouse[0].Packet.Data.Mouse.Flags == 0x0080 && mouse[1].Packet.Data.Mouse.Flags == 0x0100 &&
            mouse.All(entry => entry.Packet.Data.Mouse.MouseData == 2) && mouse[1].Time >= mouse[0].Time + 50,
            "Replay did not hold E/F through O and the side-button sequence.");
    }

    private static void FromUiThread(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception caught) { error = caught; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw error;
    }

    private static MacroRecipe Recipe(string name, params MacroStep[] steps) =>
        new() { Name = name, Steps = steps.ToList(), LockTarget = true };

    private static MacroStep Down(Keys key) => new() { Kind = ActionKind.KeyDown, Key = key };
    private static MacroStep Wait(int milliseconds) => new() { Kind = ActionKind.Wait, Milliseconds = milliseconds };

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
