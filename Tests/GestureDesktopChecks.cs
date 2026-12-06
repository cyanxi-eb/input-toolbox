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
    private const string ReceiverTitle = "Input Toolbox gesture check";

    private sealed class ReceiverKeys(Control field, Action<string> record) : IMessageFilter
    {
        public bool PreFilterMessage(ref Message message)
        {
            if (message.HWnd == field.Handle)
            {
                string? edge = message.Msg switch
                {
                    0x0100 or 0x0104 => "down",
                    0x0101 or 0x0105 => "up",
                    _ => null,
                };
                if (edge is not null)
                    record($"{edge} {(Keys)message.WParam.ToInt32()}");
            }
            return false;
        }
    }
    // This opt-in integration check only sends input to its own separate receiver process.
    internal static void Receive(string log, uint mouseMessageTag = 0)
    {
        using var form = new Form { Text = ReceiverTitle, ClientSize = new Size(520, 400),
            StartPosition = FormStartPosition.CenterScreen, KeyPreview = true };
        if (Screen.PrimaryScreen.WorkingArea.Contains(new Rectangle(350, 245, 530, 450)))
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(350, 245);
        }
        var field = new TextBox { Multiline = true, Dock = DockStyle.Fill, ImeMode = ImeMode.Disable };
        form.Controls.Add(field);
        var clock = Stopwatch.StartNew();
        using var stream = new FileStream(log, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        using var writer = new StreamWriter(stream) { AutoFlush = true };
        void Record(string value) => writer.WriteLine($"{value} {clock.ElapsedMilliseconds}");
        var keys = new ReceiverKeys(field, Record);
        field.KeyPress += (_, e) => Record("char " + (int)e.KeyChar);
        void RecordButton(string edge, MouseButtons button)
        {
            if (mouseMessageTag == 0 || unchecked((uint)GetMessageExtraInfo().ToInt64()) == mouseMessageTag)
                Record($"{edge} {button}");
        }
        field.MouseDown += (_, e) => RecordButton("down", e.Button);
        field.MouseUp += (_, e) => RecordButton("up", e.Button);
        field.MouseWheel += (_, e) => Record("wheel " + e.Delta);
        Point lastMove = new(int.MinValue, int.MinValue);
        void RecordMove()
        {
            Point point = Cursor.Position;
            if (point == lastMove) return;
            lastMove = point;
            Record($"move {point.X} {point.Y}");
        }
        field.MouseMove += (_, _) => RecordMove();
        using var movement = new Timer { Interval = 15 };
        movement.Tick += (_, _) => RecordMove();
        form.Shown += (_, _) => { field.Focus(); Record("ready"); RecordMove(); movement.Start(); };
        using var limit = new Timer { Interval = mouseMessageTag != 0 ? 780000 : 120000 };
        limit.Tick += (_, _) => form.Close();
        limit.Start();
        Application.AddMessageFilter(keys);
        try { Application.Run(form); }
        finally { Application.RemoveMessageFilter(keys); }
    }

    internal static bool Run(string mode, bool concurrent = false, bool lanes = false, bool triggers = false,
        bool precision = false, bool endurance = false, bool scenario = false)
    {
        if (DesktopGate.TrySkip(mode, out _)) return true;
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
        var triggerFixtures = triggers ? CreateTriggerFixtures() : [];
        if ((concurrent || triggers) &&
            !library.TrySave(MacroWorkspace.Create(triggers ? triggerFixtures.ToList() : [a, b])))
            throw new InvalidOperationException("Could not save desktop fixtures.");
        uint mouseMessageTag = endurance ? BitConverter.ToUInt32(Guid.NewGuid().ToByteArray(), 0) | 1U : 0;
        using var input = endurance ? new InputBroker(mouseMessageTag: mouseMessageTag) : null;
        using var form = new MainForm(watchDesktop: concurrent || triggers || precision, library: library, inputBroker: input);
        var playback = (MacroRuntimeManager)typeof(MainForm).GetField("runtime", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(form)!;
        string state = "", message = "";
        playback.Completed += (_, result, report) => { state = result; message = report; };
        Exception? failure = null;
        bool completed = false;
        Process? receiver = null;
        form.Shown += async (_, _) =>
        {
            try
            {
                await Task.Yield(); // Finish showing the launcher before its receiver can take focus.
                RequireAvailableDesktop();
                receiver = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                    $"--input-receiver \"{log}\"" + (endurance ? $" {mouseMessageTag}" : "")) { UseShellExecute = false, CreateNoWindow = true });
                {
                    AllowSetForegroundWindow((uint)receiver.Id);
                    var target = await ActivateReceiver(receiver, log);
                    if (scenario)
                    {
                        await CheckScenario(playback, target, log);
                        completed = true;
                        return;
                    }
                    if (endurance)
                    {
                        await CheckEndurance(playback, target, log);
                        completed = true;
                        return;
                    }
                    if (precision)
                    {
                        await CheckPrecision(form, playback, target, log);
                        completed = true;
                        return;
                    }
                    if (triggers)
                    {
                        await CheckTriggers(form, playback, log, triggerFixtures);
                        completed = true;
                        return;
                    }
                    if (concurrent)
                    {
                        await CheckConcurrency(form, playback, target, a, b, log);
                        completed = true;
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
                    long[] Times(string prefix) => ReadTrace(log).Where(line => line.StartsWith(prefix + " "))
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
                    int traceMark = ReadTrace(log).Length;
                    Start(drag);
                    await Complete();
                    CheckDragTrace(log, traceMark, bounds, drag);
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
                    completed = true;
                }
            }
            catch (Exception e) { failure = e; }
            finally
            {
                if (failure is not DesktopUnavailableException && DesktopGate.TryDescribe(out string reason))
                    failure = new DesktopUnavailableException(reason);
                if (!form.IsDisposed) form.Close();
            }
        };
        try { Application.Run(form); }
        finally
        {
            if (!completed && failure is null && DesktopGate.TryDescribe(out string reason))
                failure = new DesktopUnavailableException(reason);
            if (receiver is not null)
            {
                using (receiver)
                {
                    if (!receiver.HasExited && (!receiver.CloseMainWindow() || !receiver.WaitForExit(2000)))
                    {
                        receiver.Kill();
                        receiver.WaitForExit(2000);
                    }
                }
            }
            Directory.Delete(directory, recursive: true);
        }
        if (failure is DesktopUnavailableException unavailable)
        {
            DesktopGate.Skip(mode, unavailable.Message);
            return true;
        }
        if (failure != null) throw new InvalidOperationException("Desktop gesture checks failed.", failure);
        if (!completed)
            throw new InvalidOperationException("Desktop gesture checks ended before the scenario completed.");
        if (precision || endurance || scenario) Console.WriteLine($"RESULT: PASSED {mode}");
        return false;
    }

    private static async Task CheckPrecision(MainForm form, MacroRuntimeManager runtime, InputTarget target, string log)
    {
        string? state = null, failure = null;
        runtime.Completed += (_, result, message) => { state = result; if (result == "failed") failure = message; };
        MacroStep Click(int repeat = 1) => new() { Kind = ActionKind.Click, Coordinate = ClickCoordinate.TargetWindow,
            X = 100, Y = 100, Repeat = repeat, Interval = 200 };
        MacroStep Key(ActionKind kind, int hold = 0) => new() { Kind = kind, Key = Keys.W, Hold = hold };
        MacroStep Wait(int milliseconds) => new() { Kind = ActionKind.Wait, Milliseconds = milliseconds };
        MacroRecipe Recipe(string name, params MacroStep[] steps) =>
            new() { Name = name, Steps = steps.ToList(), LockTarget = true };
        double slowestStart = 0;
        void Start(MacroRecipe macro)
        {
            if (WindowsInput.GetForegroundWindow() != target.Window)
                throw new InvalidOperationException("The precision receiver lost foreground.");
            var requestTime = Stopwatch.StartNew();
            if (runtime.Start(target, IntPtr.Zero, Keys.None, macro, false) is string error)
                throw new InvalidOperationException(error);
            slowestStart = Math.Max(slowestStart, requestTime.Elapsed.TotalMilliseconds);
        }
        long[] Times(string prefix) => ReadTrace(log)
            .Where(line => line.StartsWith(prefix + " ", StringComparison.Ordinal))
            .Select(line => long.Parse(line.Split(' ').Last())).ToArray();
        void Require(bool ok, string message)
        {
            if (!ok)
                throw new InvalidOperationException(failure ?? message);
        }

        var page = Field<MacroPage>(form, "macros");
        page.SetTriggersArmed(false);
        var scratch = Recipe("quick paste fixture", new MacroStep { Kind = ActionKind.Text, Text = "z" });
        typeof(MacroPage).GetProperty("Scratch", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetSetMethod(true)!.Invoke(page, [scratch]);
        var router = Field<MacroTriggers>(form, "triggers");
        var global = Field<object>(form, "quickShortcut");
        var quick = (MacroRecipe)global.GetType().GetProperty("Recipe", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(global)!;
        var registeredQuick = Field<Dictionary<int, MacroRecipe>>(router, "shortcuts")
            .FirstOrDefault(pair => pair.Value.Id == quick.Id);
        long quickCalls = WindowsInput.SendInputCalls;
        Require(!page.TriggersArmed && router.HasBinding(quick.Id), "Quick paste was gated by the master switch.");
        if (registeredQuick.Key != 0)
            Require(PostMessage(form.Handle, WindowsInput.HotkeyMessage, new IntPtr(registeredQuick.Key), IntPtr.Zero),
                "Could not deliver the quick-paste shortcut message.");
        else if (quick.Trigger is { } quickTrigger)
        {
            router.HandleInput(new TriggerHooks.TriggerEvent(quickTrigger.Kind, true, quickTrigger.Key, quickTrigger.Button));
            router.HandleInput(new TriggerHooks.TriggerEvent(quickTrigger.Kind, false, quickTrigger.Key, quickTrigger.Button));
        }
        await Until(() => state == "succeeded" && WindowsInput.SendInputCalls > quickCalls, "quick paste with master switch off");
        Console.WriteLine("Quick paste binding passed with the trigger master switch off.");

        using var self = Process.GetCurrentProcess();
        TimeSpan cpuBefore = self.TotalProcessorTime;
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 3; i++)
            Start(Recipe("concurrent wait " + i, Wait(60000)));
        Start(Recipe("60-second click", Click(300), Wait(200)));
        Require(runtime.RunningCount == 4, "Could not start four concurrent macros.");
        await Until(() => !runtime.IsRunning, "60-second precision run", timeout: 68000);
        double elapsed = clock.Elapsed.TotalSeconds;
        double cpu = (self.TotalProcessorTime - cpuBefore).TotalSeconds;
        long[] clicks = Times("up Left");
        Console.WriteLine($"Precision repeat: {clicks.Length} clicks in {elapsed:0.000}s; first-to-last {clicks.Last() - clicks.First()} ms.");
        Console.WriteLine($"Four concurrent macros: {cpu:0.000}s CPU / {elapsed:0.000}s, {100 * cpu / elapsed:0.00}% of one core.");
        Require(clicks.Length is >= 299 and <= 301 && elapsed >= 59.95 && cpu / elapsed < 0.15,
            "Click count or four-macro CPU outside target.");

        Start(Recipe("10-second hold", Key(ActionKind.Keys, hold: 10000)));
        await Until(() => Times("up W").Length == 1, "10-second hold release", timeout: 12000);
        long held = Times("up W")[0] - Times("down W")[0];
        Console.WriteLine($"10-second hold measured {held} ms at the receiver.");
        Require(Math.Abs(held - 10000) <= 20, "10-second hold missed tolerance.");

        long calls = WindowsInput.SendInputCalls;
        Start(Recipe("parallel clicks", new MacroStep { Kind = ActionKind.Parallel,
            Lanes = [[Key(ActionKind.KeyDown), Wait(1200)], [Click(5)]] }));
        await Until(() => Times("up W").Length == 2 && Times("up Left").Length >= clicks.Length + 5, "parallel batch");
        calls = WindowsInput.SendInputCalls - calls;
        long[] combined = Times("up Left").Skip(clicks.Length).ToArray();
        long down = Times("down W")[1], up = Times("up W")[1];
        Console.WriteLine($"Parallel W + five clicks: {calls} SendInput calls, W {down}-{up} ms, clicks {combined.First()}-{combined.Last()} ms.");
        Require(calls <= 12 && combined.Length == 5 && combined.First() >= down && combined.Last() < up,
            "Parallel ownership or native batch count outside target.");

        if (!WindowsInput.TryGetWindowBounds(target.Window, out var bounds))
            throw new InvalidOperationException("Precision receiver bounds unavailable.");
        var drag = new MacroStep { Kind = ActionKind.Drag, Coordinate = ClickCoordinate.TargetWindow,
            FromX = 60, FromY = 80, X = 400, Y = 280, Milliseconds = 650 };
        int traceMark = ReadTrace(log).Length;
        state = null;
        Start(Recipe("650 ms drag", drag));
        await Until(() => state != null && ReadTrace(log).Skip(traceMark)
            .Any(line => line.StartsWith("up Left ", StringComparison.Ordinal)), "precision drag completion");
        Require(state == "succeeded", "Precision drag failed.");
        CheckDragTrace(log, traceMark, bounds, drag);

        using var testInput = new InputBroker();
        Guid escOwner = Guid.NewGuid();
        foreach (bool emergencyShortcut in new[] { true, false })
        {
            Start(Recipe("emergency stop", Key(ActionKind.KeyDown), Wait(5000)));
            await Until(() => WindowsInput.IsDown(Keys.W), "W held before urgent stop");
            clock.Restart();
            if (emergencyShortcut)
                Require(Field<bool>(form, "emergencyRegistered") &&
                    PostMessage(form.Handle, WindowsInput.HotkeyMessage, new IntPtr(5), IntPtr.Zero), "Emergency shortcut registration failed.");
            else
                Require(testInput.PressKey(escOwner, Keys.Escape), "Could not deliver Esc to the test receiver.");
            await Until(() => !WindowsInput.IsDown(Keys.W) && !runtime.IsRunning, "urgent release");
            long stopElapsed = clock.ElapsedMilliseconds;
            testInput.ReleaseOwner(escOwner);
            Console.WriteLine($"{(emergencyShortcut ? "Ctrl+Alt+Q" : "Esc")} released W in {stopElapsed} ms.");
            Require(stopElapsed <= 200 && state == "cancelled", "Urgent stop missed tolerance.");
        }

        Start(Recipe("close", Key(ActionKind.KeyDown), Wait(5000)));
        await Until(() => WindowsInput.IsDown(Keys.W), "input held before close");
        clock.Restart();
        form.Close();
        long close = clock.ElapsedMilliseconds;
        Require(runtime.SchedulerJoined && !WindowsInput.IsDown(Keys.W) && close <= 2000,
            "Close did not join the scheduler or release W.");
        Console.WriteLine($"Close released W and joined MacroScheduler in {close} ms. Slowest foreground start request: {slowestStart:0.00} ms.");
    }

    private static void CheckDragTrace(string log, int traceMark, Rectangle bounds, MacroStep drag)
    {
        var trace = ReadTrace(log).Skip(traceMark).ToArray();
        long Time(string row) => long.Parse(row.Split(' ').Last());
        long down = Time(trace.Single(row => row.StartsWith("down Left ", StringComparison.Ordinal)));
        long up = Time(trace.Single(row => row.StartsWith("up Left ", StringComparison.Ordinal)));
        var moves = trace.Where(row => row.StartsWith("move ", StringComparison.Ordinal))
            .Select(row => row.Split(' '))
            .Select(parts => (X: int.Parse(parts[1]), Y: int.Parse(parts[2]), Ms: long.Parse(parts[3])))
            .Where(move => move.Ms >= down && move.Ms <= up + 20).ToArray();
        var timings = new List<long>();
        for (int segment = 1; segment <= 10; segment++)
        {
            double fraction = segment / 10.0;
            int x = (int)Math.Round(bounds.Left + drag.FromX + (drag.X - drag.FromX) * fraction);
            int y = (int)Math.Round(bounds.Top + drag.FromY + (drag.Y - drag.FromY) * fraction);
            var hits = moves.Where(move => Math.Abs(move.X - x) <= 1 && Math.Abs(move.Y - y) <= 1 &&
                (timings.Count == 0 || move.Ms - down > timings[timings.Count - 1])).ToArray();
            if (hits.Length == 0)
                throw new InvalidOperationException($"Drag segment {segment} missing near ({x}, {y}).");
            long elapsed = hits[0].Ms - down;
            if (Math.Abs(elapsed - drag.Duration * fraction) > 80)
                throw new InvalidOperationException($"Drag segment {segment} measured {elapsed} ms.");
            timings.Add(elapsed);
        }
        Console.WriteLine($"Drag trace: [{string.Join(", ", timings)}] ms, endpoint within 1 px.");
    }

    private static async Task CheckEndurance(MacroRuntimeManager runtime, InputTarget target, string log)
    {
        const int expected = 3600, interval = 200, totalMs = expected * interval;
        var recipe = new MacroRecipe { Name = "12-minute click cadence", LockTarget = true,
            Steps =
            [
                new MacroStep { Kind = ActionKind.LoopStart, Repetitions = 4 },
                new MacroStep { Kind = ActionKind.Click, Coordinate = ClickCoordinate.TargetWindow,
                    X = 100, Y = 100, Repeat = 900, Interval = interval },
                new MacroStep { Kind = ActionKind.Wait, Milliseconds = interval },
                new MacroStep { Kind = ActionKind.LoopEnd },
            ],
        };
        string? state = null, message = null;
        runtime.Completed += (id, result, detail) =>
        {
            if (id == recipe.Id)
            {
                state = result;
                message = detail;
            }
        };
        var elapsed = Stopwatch.StartNew();
        if (runtime.Start(target, IntPtr.Zero, Keys.None, recipe, false) is string error)
            throw new InvalidOperationException(error);
        await Until(() => state is not null, "12-minute click cadence", timeout: 740000);
        long[] clicks = ReadTrace(log).Where(row => row.StartsWith("up Left ", StringComparison.Ordinal))
            .Select(row => long.Parse(row.Split(' ').Last())).ToArray();
        long cadence = clicks.Length == 0 ? 0 : clicks.Last() - clicks.First() + interval;
        long duration = elapsed.ElapsedMilliseconds;
        if (state != "succeeded")
            throw new InvalidOperationException($"Endurance stopped after {clicks.Length}/{expected} clicks at {duration} ms ({state}): {message}");
        Console.WriteLine($"Endurance: {clicks.Length}/{expected} clicks (skipped {expected - clicks.Length}), {cadence} ms by receiver, {duration} ms elapsed, expected {totalMs} ms.");
        if (clicks.Length < expected - 4 || clicks.Length > expected ||
            Math.Abs(cadence - totalMs) > 2000 || Math.Abs(duration - totalMs) > 2000 ||
            clicks.Zip(clicks.Skip(1), (before, after) => after - before).Any(gap => gap < 100))
            throw new InvalidOperationException("12-minute cadence outside tolerance.");
    }

    private static async Task CheckScenario(MacroRuntimeManager runtime, InputTarget target, string log)
    {
        var recipe = new MacroRecipe
        {
            Name = "三轮组合操作验收", LockTarget = true,
            Steps =
            [
                new MacroStep { Kind = ActionKind.Text, Text = "AA" },
                new MacroStep { Kind = ActionKind.LoopStart, Repetitions = 3 },
                new MacroStep { Kind = ActionKind.Wait, Milliseconds = 500 },
                new MacroStep { Kind = ActionKind.Text, Text = "BB" },
                new MacroStep { Kind = ActionKind.Keys, Key = Keys.A, Modifiers = Modifiers.Ctrl },
                new MacroStep { Kind = ActionKind.Click, Coordinate = ClickCoordinate.TargetWindow, X = 100, Y = 100 },
                new MacroStep { Kind = ActionKind.LoopEnd },
            ],
        };
        string? state = null;
        string? message = null;
        runtime.Completed += (id, result, detail) =>
        {
            if (id == recipe.Id)
            {
                state = result;
                message = detail;
            }
        };
        int traceMark = ReadTrace(log).Length;
        if (runtime.Start(target, IntPtr.Zero, Keys.None, recipe, false) is string error)
            throw new InvalidOperationException(error);
        await Until(() => state is not null, "three-round scenario");
        if (state != "succeeded")
            throw new InvalidOperationException(message ?? "The three-round macro did not succeed.");
        await Until(() => ReadTrace(log).Skip(traceMark).Count(row => row.StartsWith("up Left ", StringComparison.Ordinal)) >= 3,
            "three clicks at the scenario receiver");

        var expected = new List<string> { "char 65", "char 65" };
        string[] round = ["char 66", "char 66", "down Control", "down A", "up A", "up Control", "down Left", "up Left"];
        for (int number = 0; number < 3; number++)
            expected.AddRange(round);
        var actions = new HashSet<string>(expected, StringComparer.Ordinal);
        var observed = ReadTrace(log).Skip(traceMark).Select(row =>
            {
                int boundary = row.LastIndexOf(' ');
                string kind = row.Substring(0, boundary) switch
                {
                    "down ControlKey" or "down LControlKey" or "down RControlKey" => "down Control",
                    "up ControlKey" or "up LControlKey" or "up RControlKey" => "up Control",
                    var value => value,
                };
                return (Kind: kind, At: long.Parse(row.Substring(boundary + 1)));
            })
            .Where(action => actions.Contains(action.Kind))
            .ToArray();
        if (!observed.Select(action => action.Kind).SequenceEqual(expected))
            throw new InvalidOperationException("Scenario event order differed: " + string.Join(", ", observed.Select(action => action.Kind)));
        var gaps = new List<long>();
        for (int number = 0; number < 3; number++)
        {
            int first = 2 + number * round.Length;
            long gap = observed[first].At - observed[first - 1].At;
            if (gap < 400)
                throw new InvalidOperationException($"Scenario round {number + 1} waited only {gap} ms.");
            gaps.Add(gap);
        }
        Console.WriteLine($"Scenario: 3 rounds of text, Ctrl+A and click, waits [{string.Join(", ", gaps)}] ms, macro {state}.");
    }

    private static MacroRecipe[] CreateTriggerFixtures()
    {
        MacroRecipe Binding(string name, MacroTrigger trigger, params MacroStep[] steps) =>
            new() { Name = name, Trigger = trigger, Steps = steps.ToList(), Enabled = false, LockTarget = true };
        MacroStep Wait(int milliseconds) => new() { Kind = ActionKind.Wait, Milliseconds = milliseconds };
        MacroStep Hold(Keys key) => new() { Kind = ActionKind.KeyDown, Key = key };
        MacroTrigger Shortcut(Modifiers modifiers = Modifiers.Ctrl) =>
            new() { Kind = TriggerKind.Shortcut, Modifiers = modifiers, Key = Keys.F11 };
        MacroTrigger Key(TriggerMode mode) => new() { Kind = TriggerKind.Key, Key = Keys.W, Mode = mode };
        return
        [
            Binding("快捷键试跑", Shortcut(Modifiers.Ctrl | Modifiers.Shift), Wait(1000)),
            Binding("快捷键甲", Shortcut(), Wait(1000)),
            Binding("快捷键乙", Shortcut(), Wait(1000)),
            Binding("单键按下", Key(TriggerMode.Press), Hold(Keys.E), Wait(700)),
            Binding("单键按住", Key(TriggerMode.Hold), Hold(Keys.W), Hold(Keys.E), Wait(5000)),
            Binding("单键切换", Key(TriggerMode.Toggle), Hold(Keys.E), Wait(5000)),
            Binding("左键触发", new MacroTrigger { Kind = TriggerKind.MouseButton, Button = TriggerButton.Left },
                new MacroStep { Kind = ActionKind.Click, Coordinate = ClickCoordinate.TargetWindow, X = 100, Y = 100 }, Wait(100)),
            Binding("可用快捷键冲突", Shortcut(Modifiers.Ctrl | Modifiers.Shift), Wait(1000)),
        ];
    }

    private static async Task CheckTriggers(MainForm form, MacroRuntimeManager runtime, string log, MacroRecipe[] recipes)
    {
        var shortcut = recipes[0];
        var firstConflict = recipes[1];
        var secondConflict = recipes[2];
        var press = recipes[3];
        var hold = recipes[4];
        var toggle = recipes[5];
        var mouse = recipes[6];
        var page = Field<MacroPage>(form, "macros");
        var arm = Field<CheckBox>(page, "arm");
        var presets = Field<ListBox>(page, "presets");
        var menu = Field<ContextMenuStrip>(page, "presetMenu");
        var router = Field<MacroTriggers>(form, "triggers");
        var routes = Field<Dictionary<int, MacroRecipe>>(router, "shortcuts");
        var fixtureIds = recipes.Select(recipe => recipe.Id).ToHashSet();
        IEnumerable<KeyValuePair<int, MacroRecipe>> Registered() => routes.Where(pair => fixtureIds.Contains(pair.Value.Id));
        var history = Field<Queue<RunHistoryEntry>>(form, "history");
        var outcomes = new List<(Guid Macro, string State)>();
        runtime.Completed += (id, state, _) => outcomes.Add((id, state));

        void Check(bool ok, string error)
        {
            if (!ok)
                throw new InvalidOperationException(error);
        }
        void Change(MacroRecipe recipe)
        {
            var selected = presets.Items.OfType<MacroRecipe>().Single(item => item.Id == recipe.Id);
            bool previous = selected.Enabled;
            presets.SelectedItem = selected;
            menu.Items[0].PerformClick();
            bool enabled = presets.Items.OfType<MacroRecipe>().Single(item => item.Id == recipe.Id).Enabled;
            Check(enabled != previous, "Toggle menu did not persist " + recipe.Name + " · " + Field<Label>(form, "status").Text);
            if (enabled && recipe.Trigger!.Kind is TriggerKind.Key or TriggerKind.MouseButton)
                Check(!router.HooksFailed, "Could not install Windows low-level hooks.");
        }
        void W(bool down) => router.HandleInput(new TriggerHooks.TriggerEvent(TriggerKind.Key, down, Keys.W));
        void TapW() { W(true); W(false); }
        void Left()
        {
            router.HandleInput(new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, true));
            router.HandleInput(new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, false));
        }
        long[] Times(string prefix) => ReadTrace(log)
            .Where(entry => entry.StartsWith(prefix + " ", StringComparison.Ordinal))
            .Select(entry => long.Parse(entry.Split(' ').Last())).ToArray();

        arm.Checked = true;
        TapW();
        Check(runtime.RunningCount == 0 && !Registered().Any(), "Disabled shortcut or key was routed.");
        Change(shortcut);
        Check(Registered().Any(pair => pair.Value.Id == shortcut.Id),
            "The enabled shortcut could not register · " + Field<Label>(form, "status").Text);
        int hotkeyId = Registered().Single(entry => entry.Value.Id == shortcut.Id).Key;
        Check(PostMessage(form.Handle, WindowsInput.HotkeyMessage, new IntPtr(hotkeyId), IntPtr.Zero),
            "Could not dispatch the registered shortcut.");
        await Until(() => runtime.FindRunId(shortcut.Id) != null, "enabled shortcut");
        runtime.StopRun(shortcut.Id);
        Change(shortcut);
        Check(!Registered().Any(), "Disabling did not unregister the shortcut.");
        Console.WriteLine("Master on: disabled shortcut/key had 0 starts, enabled shortcut started once, disabling cleared its registration.");

        Change(press);
        using (var testInput = new InputBroker())
            Check(testInput.TapKeys(Guid.NewGuid(), 0, Keys.W), "Could not inject the keyboard loopback event.");
        var drain = Stopwatch.StartNew();
        await Until(() => Times("up W").Length == 1 && drain.ElapsedMilliseconds >= 750, "native injected key filter");
        Check(runtime.RunningCount == 0 && outcomes.All(item => item.Macro != press.Id),
            "The native keyboard hook accepted an injected W.");
        int priorW = Times("up W").Length;

        TapW();
        await Until(() => Times("down E").Length == 1, "Press sent E");
        Guid? first = runtime.FindRunId(press.Id);
        TapW();
        Check(first.HasValue && runtime.FindRunId(press.Id) == first && history.Any(line => line.Report.Contains("已在运行")),
            "Press restarted or did not log the duplicate.");
        await Until(() => outcomes.Count(item => item.Macro == press.Id) == 1 && Times("up E").Length == 1,
            "Press finished");
        Console.WriteLine($"Press: 1 run, receiver E down/up {Times("down E")[0]}/{Times("up E")[0]} ms, repeated press logged.");

        for (int i = 0; i < 20; i++)
            TapW();
        Check(runtime.RunningCount == 1, "Rapid key presses accumulated runs.");
        await Until(() => runtime.RunningCount == 0 && outcomes.Count(item => item.Macro == press.Id) == 2 &&
            Times("up E").Length == 2, "rapid presses drained");
        Console.WriteLine("20 presses: peak 1 run, final 0 runs.");
        Change(press);

        Change(hold);
        W(true);
        await Until(() => Times("down W").Length == priorW + 1 && Times("down E").Length == 3, "Hold sent W and E");
        W(false);
        await Until(() => Times("up W").Length == priorW + 1 && Times("up E").Length == 3 && !runtime.IsRunning, "Hold released W and E");
        Check(outcomes.Last() == (hold.Id, "cancelled") && !WindowsInput.IsDown(Keys.W) && !WindowsInput.IsDown(Keys.E),
            "Hold release left keys down.");
        Console.WriteLine($"Hold: W down/up {Times("down W")[priorW]}/{Times("up W")[priorW]} ms; E down/up {Times("down E")[2]}/{Times("up E")[2]} ms.");
        Change(hold);

        Change(toggle);
        TapW();
        Guid? toggleFirst = runtime.FindRunId(toggle.Id);
        TapW();
        Check(toggleFirst.HasValue && !runtime.IsRunning, "Second Toggle press did not stop the original run.");
        TapW();
        Guid? toggleThird = runtime.FindRunId(toggle.Id);
        Check(toggleThird.HasValue && toggleThird != toggleFirst, "Third Toggle press did not start a new run.");
        runtime.StopRun(toggle.Id);
        Console.WriteLine("Toggle: start / stop / start, two different run IDs.");
        Change(toggle);

        Change(mouse);
        Left(); // Route the physical classification at the hook boundary without sending a real user click.
        await Until(() => outcomes.Count(item => item.Macro == mouse.Id) == 1 && Times("up Left").Length == 1,
            "Mouse trigger sent its own click");
        int count = outcomes.Count;
        drain.Restart();
        await Until(() => drain.ElapsedMilliseconds >= 750, "three native queue drains");
        Check(outcomes.Count == count && runtime.RunningCount == 0 && Times("up Left").Length == 1,
            "The real Windows hook retriggered from the macro's injected left click.");
        Console.WriteLine($"Mouse: receiver left up {Times("up Left")[0]} ms, 1 run, 0 retriggers across three queue drains.");

        Change(firstConflict);
        Change(secondConflict);
        string status = Field<Label>(form, "status").Text;
        Check(status.Contains(firstConflict.Name) && status.Contains(secondConflict.Name) && status.Contains("Ctrl + F11"),
            "Save conflict did not show both macro names.");
        int registeredCount = Registered().Count();
        Check(registeredCount <= 1, "Both conflicting shortcuts were registered.");
        Console.WriteLine($"Conflicting Ctrl+F11: 2 saved bindings, {registeredCount} registrations, warning names both macros.");

        Change(firstConflict);
        Change(secondConflict);
        Change(shortcut);
        Change(recipes[7]);
        Check(Registered().Select(pair => pair.Value.Id).SequenceEqual(new[] { shortcut.Id }),
            "A registerable duplicate did not keep the first enabled binding.");
        Console.WriteLine("Conflicting Ctrl+Shift+F11: one registration, first enabled macro won.");
        Change(recipes[7]);
        Change(press);
        hotkeyId = Registered().Single().Key;
        arm.Checked = false;
        TapW();
        Left();
        Check(PostMessage(form.Handle, WindowsInput.HotkeyMessage, new IntPtr(hotkeyId), IntPtr.Zero),
            "Could not deliver the disarmed shortcut message.");
        drain.Restart();
        await Until(() => drain.ElapsedMilliseconds >= 300, "master switch time");
        Check(!Registered().Any() && runtime.RunningCount == 0 && outcomes.Count == count,
            "Master switch off accepted an input or left registrations.");
        Console.WriteLine("Master off: 0 new runs, 0 registered per-macro shortcuts.");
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
        int previousEvents = ReadTrace(log).Length;
        long[] Times(string prefix) => ReadTrace(log).Skip(previousEvents)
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
    private static extern IntPtr GetMessageExtraInfo();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint sourceThreadId, uint targetThreadId, bool attach);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private const int SwRestore = 9;
    private static async Task<InputTarget> ActivateReceiver(Process receiver, string log)
    {
        IntPtr window = IntPtr.Zero;
        await Until(() =>
        {
            receiver.Refresh();
            if (receiver.HasExited)
                throw new InvalidOperationException($"Receiver {receiver.Id} exited before showing its window ({receiver.ExitCode}).");
            window = receiver.MainWindowHandle;
            return IsReceiver(window, (uint)receiver.Id) && File.Exists(log) &&
                ReadTrace(log).Any(row => row.StartsWith("ready ", StringComparison.Ordinal));
        }, $"receiver startup (PID {receiver.Id}, expected '{ReceiverTitle}')");
        for (int attempt = 0; attempt < 3; attempt++)
        {
            RequireAvailableDesktop();
            if (!IsReceiver(window, (uint)receiver.Id))
                throw new InvalidOperationException($"Receiver window changed for PID {receiver.Id}.");
            IntPtr currentForeground = WindowsInput.GetForegroundWindow();
            if (currentForeground == window)
                return WindowsInput.TargetFromWindow(window);
            uint current = GetCurrentThreadId();
            uint foreground = currentForeground == IntPtr.Zero
                ? 0
                : WindowsInput.GetWindowThreadProcessId(currentForeground, out _);
            uint targetThread = WindowsInput.GetWindowThreadProcessId(window, out _);
            bool attachedForeground = foreground != 0 && foreground != current && AttachThreadInput(current, foreground, true);
            bool attachedTarget = targetThread != 0 && targetThread != current && targetThread != foreground &&
                AttachThreadInput(current, targetThread, true);
            try
            {
                ShowWindow(window, SwRestore);
                BringWindowToTop(window);
                WindowsInput.SetForegroundWindow(window);
            }
            finally
            {
                if (attachedTarget) AttachThreadInput(current, targetThread, false);
                if (attachedForeground) AttachThreadInput(current, foreground, false);
            }
            await Task.Delay(150);
            if (WindowsInput.GetForegroundWindow() == window && IsReceiver(window, (uint)receiver.Id))
                return WindowsInput.TargetFromWindow(window);
        }
        throw new InvalidOperationException($"Foreground activation failed after 3 attempts for receiver PID {receiver.Id}, HWND 0x{window.ToInt64():X}.");
    }

    private static bool IsReceiver(IntPtr window, uint process) =>
        window != IntPtr.Zero && WindowsInput.GetWindowThreadProcessId(window, out uint actual) != 0 &&
        actual == process && string.Equals(WindowsInput.WindowTitle(window), ReceiverTitle, StringComparison.Ordinal);

    private sealed class DesktopUnavailableException(string message) : Exception(message);

    private static void RequireAvailableDesktop()
    {
        if (DesktopGate.TryDescribe(out string reason))
            throw new DesktopUnavailableException(reason);
    }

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
        int Count(string prefix) => ReadTrace(log).Count(line => line.StartsWith(prefix + " ", StringComparison.Ordinal));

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
            var nextTarget = await ActivateReceiver(second, secondLog);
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

    private static string[] ReadTrace(string log)
    {
        using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        string text = reader.ReadToEnd();
        int lastNewline = text.LastIndexOf('\n');
        return lastNewline < 0 ? [] : text.Substring(0, lastNewline)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
    }

    private static async Task Until(Func<bool> ready, string condition, int timeout = 6000)
    {
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            RequireAvailableDesktop();
            if (ready()) return;
            if (elapsed.ElapsedMilliseconds > timeout)
                throw new TimeoutException($"Timed out waiting for {condition}.");
            await Task.Delay(15);
        }
    }
}
