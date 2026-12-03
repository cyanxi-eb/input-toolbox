using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KeyboardTyper.Checks;

internal static class GestureDesktopChecks
{
    // This opt-in integration check only sends input to its own separate receiver process.
    internal static void Receive(string log)
    {
        using var form = new Form { Text = "Input Toolbox gesture check", ClientSize = new Size(520, 400),
            StartPosition = FormStartPosition.CenterScreen, KeyPreview = true };
        if (Screen.PrimaryScreen.WorkingArea.Contains(new Rectangle(350, 245, 530, 450)))
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(350, 245);
        }
        var field = new TextBox { Multiline = true, Dock = DockStyle.Fill, ImeMode = ImeMode.Disable };
        form.Controls.Add(field);
        var clock = Stopwatch.StartNew();
        void Record(string value) => File.AppendAllText(log, $"{value} {clock.ElapsedMilliseconds}{Environment.NewLine}");
        field.KeyDown += (_, e) => Record("down " + e.KeyCode);
        field.KeyUp += (_, e) => Record("up " + e.KeyCode);
        field.MouseUp += (_, e) => Record("up " + e.Button);
        field.MouseWheel += (_, e) => Record("wheel " + e.Delta);
        using var activation = new Timer { Interval = 120 };
        activation.Tick += (_, _) =>
        {
            if (WindowsInput.GetForegroundWindow() == form.Handle || WindowsInput.SetForegroundWindow(form.Handle))
                activation.Stop();
        };
        form.Shown += (_, _) => { form.Activate(); field.Focus(); Record("ready"); activation.Start(); };
        using var limit = new Timer { Interval = 45000 };
        limit.Tick += (_, _) => form.Close();
        limit.Start();
        Application.Run(form);
    }

    internal static void Run(bool concurrent = false, bool lanes = false)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"InputToolbox-gesture-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string log = Path.Combine(directory, "events.txt");
        var library = new MacroLibrary(directory);
        var a = new MacroRecipe
        {
            Name = "连点测试", LockTarget = true,
            Trigger = new MacroTrigger { Kind = TriggerKind.Shortcut, Key = Keys.F11, Modifiers = Modifiers.Ctrl | Modifiers.Shift },
            Steps = [new MacroStep { Kind = ActionKind.Click, Coordinate = ClickCoordinate.TargetWindow,
                X = 100, Y = 100, Repeat = 5, Interval = 200 }],
        };
        var b = new MacroRecipe
        {
            Name = "长按测试", LockTarget = true,
            Trigger = new MacroTrigger { Kind = TriggerKind.Shortcut, Key = Keys.F12, Modifiers = Modifiers.Ctrl | Modifiers.Shift },
            Steps = [new MacroStep { Kind = ActionKind.Keys, Key = Keys.W, Hold = 1200 }],
        };
        if (concurrent && !library.TrySave(MacroWorkspace.Create([a, b])))
            throw new InvalidOperationException("Could not save desktop fixtures.");
        using var form = new MainForm(watchDesktop: concurrent, library: library);
        var playback = (MacroRuntimeManager)typeof(MainForm).GetField("runtime", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(form)!;
        string state = "", message = "";
        playback.Completed += (_, result, report) => { state = result; message = report; };
        Exception? failure = null;
        form.Shown += async (_, _) =>
        {
            try
            {
                await Task.Yield(); // Finish showing the launcher before its receiver can take focus.
                form.Activate();
                using var receiver = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                    $"--input-receiver \"{log}\"") { UseShellExecute = false, CreateNoWindow = true });
                try
                {
                    AllowSetForegroundWindow((uint)receiver.Id);
                    await Until(() => { receiver.Refresh(); return File.Exists(log) && receiver.MainWindowHandle != IntPtr.Zero; }, "receiver startup");
                    var target = WindowsInput.TargetFromWindow(receiver.MainWindowHandle);
                    await Until(() => WindowsInput.GetForegroundWindow() == target.Window ||
                        (WindowsInput.SetForegroundWindow(target.Window) && WindowsInput.GetForegroundWindow() == target.Window),
                        "foreground activation");
                    if (concurrent)
                    {
                        await CheckConcurrency(form, playback, target, a, b, log);
                        return;
                    }
                    void Start(params MacroStep[] steps)
                    {
                        if (WindowsInput.GetForegroundWindow() != target.Window)
                            throw new InvalidOperationException("Receiver lost foreground.");
                        state = "";
                        string? error = playback.Start(target, IntPtr.Zero, Keys.None, new MacroRecipe
                            { Name = "fixture", Steps = steps.ToList(), LockTarget = true }, pinFocus: false);
                        if (error != null) throw new InvalidOperationException(error);
                    }
                    async Task Complete()
                    {
                        await Until(() => !playback.IsRunning, "playback completion");
                        if (state != "succeeded") throw new InvalidOperationException(message);
                        await Task.Delay(60);
                    }
                    long[] Times(string prefix) => File.ReadAllLines(log).Where(line => line.StartsWith(prefix + " "))
                        .Select(line => long.Parse(line.Split(' ').Last())).ToArray();
                    var key = new MacroStep { Kind = ActionKind.Keys, Key = Keys.W, Hold = 1200 };
                    var click = new MacroStep { Kind = ActionKind.Click, Coordinate = ClickCoordinate.TargetWindow,
                        X = 100, Y = 100, Repeat = 5, Interval = 200 };
                    var wheel = new MacroStep { Kind = ActionKind.Wheel, Coordinate = ClickCoordinate.TargetWindow,
                        X = 100, Y = 100, Delta = -360 };
                    Start(key, click, wheel);
                    await Complete();
                    long hold = Times("up W").Single() - Times("down W").First();
                    long[] clicks = Times("up Left");
                    if (hold < 1150 || hold > 1450 || clicks.Length != 5 ||
                        clicks.Zip(clicks.Skip(1), (a, b) => b - a).Any(gap => gap < 175 || gap > 300) ||
                        Times("wheel -360").Length != 1)
                        throw new InvalidOperationException("Incorrect hold duration, repeat cadence or wheel delta.");
                    Console.WriteLine($"Receiver: W held {hold} ms, click timestamps [{string.Join(", ", clicks)}] ms, wheel -360.");

                    if (lanes)
                        await CheckLanes(form, playback, target, log);

                    var drag = new MacroStep { Kind = ActionKind.Drag, Coordinate = ClickCoordinate.TargetWindow,
                        FromX = 60, FromY = 80, X = 420, Y = 300, Milliseconds = 650 };
                    if (!WindowsInput.TryGetWindowBounds(target.Window, out var bounds))
                        throw new InvalidOperationException("Receiver bounds unavailable.");
                    if (bounds.Contains(400, 300) && bounds.Contains(800, 600))
                    {
                        drag.FromX = 400 - bounds.Left;
                        drag.FromY = 300 - bounds.Top;
                        drag.X = 800 - bounds.Left;
                        drag.Y = 600 - bounds.Top;
                    }
                    Start(drag);
                    await Complete();
                    if (Math.Abs(Cursor.Position.X - bounds.Left - drag.X) > 1 ||
                        Math.Abs(Cursor.Position.Y - bounds.Top - drag.Y) > 1)
                        throw new InvalidOperationException("Drag did not reach its endpoint.");
                    Start(drag);
                    await Until(() => WindowsInput.IsDown(Keys.LButton) && Cursor.Position.X > bounds.Left + drag.FromX + 5, "drag progress");
                    playback.Cancel();
                    await Until(() => !WindowsInput.IsDown(Keys.LButton), "button release");
                    if (state != "cancelled") throw new InvalidOperationException("Drag was not cancelled.");
                    Console.WriteLine("Drag reached its endpoint; cancelling the next drag released the left button.");

                    Start(new MacroStep { Kind = ActionKind.KeyDown, Key = Keys.W, Modifiers = Modifiers.Shift },
                        new MacroStep { Kind = ActionKind.Wait, Milliseconds = 3000 });
                    await Until(() => WindowsInput.IsDown(Keys.W) && WindowsInput.IsDown(Keys.LShiftKey), "held chord");
                    form.Close();
                    if (WindowsInput.IsDown(Keys.W) || WindowsInput.IsDown(Keys.LShiftKey))
                        throw new InvalidOperationException("Keys remained down after closing the workbench.");
                    Console.WriteLine("Closing the real main window released W and Shift.");
                }
                finally { receiver.CloseMainWindow(); receiver.WaitForExit(2000); }
            }
            catch (Exception e) { failure = e; }
            finally { if (!form.IsDisposed) form.Close(); }
        };
        try { Application.Run(form); }
        finally { Directory.Delete(directory, recursive: true); }
        if (failure != null) throw new InvalidOperationException("Desktop gesture checks failed.", failure);
    }

    private static async Task CheckLanes(MainForm form, MacroRuntimeManager runtime, InputTarget target, string log)
    {
        var outcomes = new Dictionary<Guid, (string State, string Message)>();
        runtime.Completed += (id, state, message) => outcomes[id] = (state, message);
        MacroStep Key(ActionKind kind, Keys key) => new() { Kind = kind, Key = key };
        MacroStep Wait(int ms) => new() { Kind = ActionKind.Wait, Milliseconds = ms };
        MacroStep Group(params List<MacroStep>[] tracks) => new() { Kind = ActionKind.Parallel, Lanes = tracks.ToList() };
        MacroStep Pointer(ActionKind kind, int x = 100) =>
            new() { Kind = kind, Coordinate = ClickCoordinate.TargetWindow, X = x, Y = 100 };
        MacroRecipe Recipe(params MacroStep[] steps) =>
            new() { Name = "parallel fixture", Steps = steps.ToList(), LockTarget = true };

        void Start(MacroRecipe macro)
        {
            if (WindowsInput.GetForegroundWindow() != target.Window)
                throw new InvalidOperationException("Receiver lost foreground.");
            if (runtime.Start(target, IntPtr.Zero, Keys.None, macro, pinFocus: false) is string message)
                throw new InvalidOperationException(message);
        }
        int previousEvents = File.ReadAllLines(log).Length;
        long[] Times(string prefix) => File.ReadAllLines(log).Skip(previousEvents)
            .Where(line => line.StartsWith(prefix + " ", StringComparison.Ordinal))
            .Select(line => long.Parse(line.Split(' ').Last())).ToArray();

        var timeline = Recipe(Group([Key(ActionKind.KeyDown, Keys.W), Wait(1200)],
            [Wait(200), Pointer(ActionKind.Click)]), Key(ActionKind.Keys, Keys.E));
        var reopened = MacroCode.ReadMacro(MacroCode.Write(timeline));
        foreach (var macro in new[] { timeline, reopened })
        {
            int sample = Times("down W").Length;
            Start(macro);
            await Until(() => outcomes.ContainsKey(macro.Id) && Times("up E").Length > sample, "parallel completion");
            long from = Times("down W")[sample];
            long click = Times("up Left")[sample] - from;
            long hold = Times("up W")[sample] - from;
            if (outcomes[macro.Id].State != "succeeded" || click is < 150 or > 350 ||
                hold is < 1150 or > 1500 || Times("down E")[sample] < Times("up W")[sample])
                throw new InvalidOperationException("Parallel event timing or parent continuation did not match.");
            Console.WriteLine($"Parallel receiver: click +{click} ms, W release +{hold} ms, then parent E.");
        }

        var differentWaits = Recipe(Group([Wait(100), Key(ActionKind.Keys, Keys.A)],
            [Wait(1200), Key(ActionKind.Keys, Keys.B)]));
        var stopwatch = Stopwatch.StartNew();
        Start(differentWaits);
        await Until(() => Times("up A").Length != 0, "short track");
        if (!runtime.IsRunning || Times("up B").Length != 0)
            throw new InvalidOperationException("The short track changed the long track deadline.");
        await Until(() => !runtime.IsRunning && Times("up B").Length != 0, "long track");
        long gap = Times("up B").Single() - Times("up A").Single();
        if (gap < 1000 || stopwatch.ElapsedMilliseconds < 1150 || outcomes[differentWaits.Id].State != "succeeded")
            throw new InvalidOperationException("Parallel join completed early.");
        Console.WriteLine($"100/1200 ms tracks completed {gap} ms apart.");

        var stopped = Recipe(Group([Key(ActionKind.KeyDown, Keys.W), Wait(5000)],
            [Pointer(ActionKind.MouseDown), Wait(5000)]));
        Start(stopped);
        await Until(() => WindowsInput.IsDown(Keys.W) && WindowsInput.IsDown(Keys.LButton), "key and button held");
        Field<Button>(Field<MacroPage>(form, "macros"), "stop").PerformClick();
        await Until(() => outcomes.ContainsKey(stopped.Id) && !WindowsInput.IsDown(Keys.W) && !WindowsInput.IsDown(Keys.LButton),
            "parallel stop released both tracks");
        if (outcomes[stopped.Id].State != "cancelled")
            throw new InvalidOperationException("Stop button did not cancel the group.");
        Console.WriteLine("Workbench Stop All released both a key and a mouse button.");

        var fault = Recipe(Group([Key(ActionKind.KeyDown, Keys.W), Wait(5000)],
            [Wait(200), Pointer(ActionKind.Click, x: 20000)]));
        Start(fault);
        await Until(() => WindowsInput.IsDown(Keys.W), "key held before invalid click");
        await Until(() => outcomes.ContainsKey(fault.Id) && !WindowsInput.IsDown(Keys.W), "invalid click cleaned up");
        if (outcomes[fault.Id].State != "failed" || !outcomes[fault.Id].Message.Contains("坐标范围"))
            throw new InvalidOperationException("Invalid click did not stop the whole run.");
        Console.WriteLine("A rejected pointer action stopped the group and released W.");

        var longHold = Recipe(Group([Key(ActionKind.KeyDown, Keys.W), Wait(20000)],
            [Wait(100)]));
        Start(longHold);
        await Until(() => WindowsInput.IsDown(Keys.W), "20-second W press");
        stopwatch.Restart();
        await Until(() => !WindowsInput.IsDown(Keys.W), "20-second W release", timeout: 23000);
        if (stopwatch.ElapsedMilliseconds < 19500 || outcomes[longHold.Id].State != "succeeded")
            throw new InvalidOperationException("The watchdog released the live track early.");
        Console.WriteLine($"Parallel W held {stopwatch.ElapsedMilliseconds} ms past watchdog threshold.");
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr target, uint msg, IntPtr id, IntPtr data);

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;

    private static async Task CheckConcurrency(MainForm form, MacroRuntimeManager runtime, InputTarget target,
        MacroRecipe a, MacroRecipe b, string log)
    {
        var page = Field<MacroPage>(form, "macros");
        var arm = Field<CheckBox>(page, "arm");
        arm.Checked = true;
        var triggers = Field<MacroTriggers>(form, "triggers");
        var hotkeys = Field<Dictionary<int, MacroRecipe>>(triggers, "shortcuts");
        var status = Field<Label>(form, "status");
        var completed = new Dictionary<Guid, string>();
        runtime.Completed += (id, state, _) => completed[id] = state;

        void Trigger(MacroRecipe macro)
        {
            int id = hotkeys.Single(entry => entry.Value.Id == macro.Id).Key;
            if (!PostMessage(form.Handle, WindowsInput.HotkeyMessage, new IntPtr(id), IntPtr.Zero))
                throw new InvalidOperationException("Could not deliver the registered shortcut.");
        }
        void Start(MacroRecipe macro)
        {
            string? error = runtime.Start(target, IntPtr.Zero, Keys.None, macro, pinFocus: false);
            if (error != null) throw new InvalidOperationException(error);
        }
        int Count(string prefix) => File.ReadAllLines(log).Count(line => line.StartsWith(prefix + " ", StringComparison.Ordinal));

        using var testInput = new InputBroker();
        Guid owner = Guid.NewGuid();
        Trigger(a);
        await Until(() => Count("up Left") == 1, "first click");
        if (!testInput.PressKey(owner, Keys.LShiftKey))
            throw new InvalidOperationException("Could not simulate holding a shortcut modifier.");
        var modifierHeld = Stopwatch.StartNew();
        await Until(() => modifierHeld.ElapsedMilliseconds >= 260, "shortcut modifier held across a click deadline");
        if (!runtime.RunningMacroIds.Contains(a.Id) || Count("up Left") != 1)
            throw new InvalidOperationException("The first macro stopped or sent a click while a shortcut modifier was down.");
        Trigger(b);
        testInput.ReleaseOwner(owner);
        await Until(() => runtime.RunningCount == 2 && WindowsInput.IsDown(Keys.W), "concurrent shortcuts");
        if (!status.Text.Contains("正在运行 2 个宏"))
            throw new InvalidOperationException("The workbench did not report two running macros.");
        await Until(() => !runtime.IsRunning && !WindowsInput.IsDown(Keys.W) && Count("up Left") == 5,
            "five clicks and W release");
        if (completed[a.Id] != "succeeded" || completed[b.Id] != "succeeded" || Count("up W") != 1)
            throw new InvalidOperationException("Concurrent shortcuts did not complete independently.");
        Console.WriteLine("Registered shortcut dispatch ran both macros; workbench showed two, receiver saw five clicks and W release.");

        Trigger(a);
        Trigger(b);
        await Until(() => runtime.RunningCount == 2 && WindowsInput.IsDown(Keys.W), "second overlapping run");
        var presets = Field<ListBox>(page, "presets");
        presets.SelectedItem = presets.Items.OfType<MacroRecipe>().Single(macro => macro.Id == a.Id);
        var menu = Field<ContextMenuStrip>(page, "menus");
        menu.Items.Cast<ToolStripItem>().Single(item => item.Text == "停止当前宏").PerformClick();
        if (runtime.RunningCount != 1 || !runtime.RunningMacroIds.Contains(b.Id) || !WindowsInput.IsDown(Keys.W))
            throw new InvalidOperationException("Stopping the click macro released the other macro's W.");
        await Until(() => !runtime.IsRunning && !WindowsInput.IsDown(Keys.W), "independent release");
        Console.WriteLine("Stopping the selected macro left W held until the other macro ended.");

        var holdW = new MacroRecipe { Name = "W", LockTarget = true,
            Steps = [new MacroStep { Kind = ActionKind.KeyDown, Key = Keys.W },
                new MacroStep { Kind = ActionKind.Wait, Milliseconds = 5000 }] };
        var holdE = new MacroRecipe { Name = "E", LockTarget = true,
            Steps = [new MacroStep { Kind = ActionKind.KeyDown, Key = Keys.E },
                new MacroStep { Kind = ActionKind.Wait, Milliseconds = 5000 }] };
        foreach (string stopBy in new[] { "全部停止", "Ctrl+Alt+Q", "Esc" })
        {
            Start(holdW);
            Start(holdE);
            await Until(() => WindowsInput.IsDown(Keys.W) && WindowsInput.IsDown(Keys.E), "two held keys");
            switch (stopBy)
            {
                case "全部停止":
                    Field<Button>(page, "stop").PerformClick();
                    break;
                case "Ctrl+Alt+Q":
                    if (!Field<bool>(form, "emergencyRegistered") ||
                        !PostMessage(form.Handle, WindowsInput.HotkeyMessage, new IntPtr(5), IntPtr.Zero))
                        throw new InvalidOperationException("Could not deliver the emergency shortcut.");
                    break;
                case "Esc":
                    if (!testInput.PressKey(owner, Keys.Escape))
                        throw new InvalidOperationException("Could not press Esc in the isolated receiver.");
                    break;
            }
            await Until(() => !runtime.IsRunning && !WindowsInput.IsDown(Keys.W) && !WindowsInput.IsDown(Keys.E), stopBy);
            testInput.ReleaseOwner(owner);
            Console.WriteLine($"{stopBy}: both runs stopped and both keys released.");
        }

        int previousClicks = Count("up Left");
        Field<Button>(page, "play").PerformClick();
        await Until(() => runtime.RunningMacroIds.Contains(a.Id), "workbench run button");
        await Until(() => !runtime.IsRunning && Count("up Left") == previousClicks + 5, "workbench macro completed");
        Console.WriteLine("The workbench run button still ran the selected single macro.");

        Start(holdW);
        await Until(() => WindowsInput.IsDown(Keys.W), "W in the first locked window");
        string secondLog = log + ".second";
        using var second = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
            $"--input-receiver \"{secondLog}\"") { UseShellExecute = false, CreateNoWindow = true });
        try
        {
            AllowSetForegroundWindow((uint)second.Id);
            await Until(() => { second.Refresh(); return File.Exists(secondLog) && second.MainWindowHandle != IntPtr.Zero; },
                "second receiver");
            var nextTarget = WindowsInput.TargetFromWindow(second.MainWindowHandle);
            await Until(() => WindowsInput.GetForegroundWindow() == nextTarget.Window ||
                (WindowsInput.SetForegroundWindow(nextTarget.Window) && WindowsInput.GetForegroundWindow() == nextTarget.Window),
                "second receiver foreground");
            string? error = runtime.Start(nextTarget, IntPtr.Zero, Keys.None, holdE, pinFocus: false);
            if (error != null) throw new InvalidOperationException(error);
            await Until(() => !runtime.RunningMacroIds.Contains(holdW.Id) && !WindowsInput.IsDown(Keys.W) &&
                WindowsInput.IsDown(Keys.E), "independent foreground gates");
            if (completed[holdW.Id] != "failed" || !runtime.RunningMacroIds.Contains(holdE.Id))
                throw new InvalidOperationException("Switching foreground affected the wrong macro.");
            form.Close();
            if (WindowsInput.IsDown(Keys.E))
                throw new InvalidOperationException("Closing the workbench left E held.");
            Console.WriteLine("Two windows: the run locked to the old foreground stopped, the other ran, and closing released E.");
        }
        finally { second.CloseMainWindow(); second.WaitForExit(2000); }
    }

    private static async Task Until(Func<bool> ready, string condition, int timeout = 6000)
    {
        var elapsed = Stopwatch.StartNew();
        while (!ready())
        {
            if (elapsed.ElapsedMilliseconds > timeout)
                throw new TimeoutException($"Timed out waiting for {condition}.");
            await Task.Delay(15);
        }
    }
}
