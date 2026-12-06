using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace KeyboardTyper.Checks;

internal static class PrecisionChecks
{
    internal class Desktop : MacroRuntimeManager.Desktop
    {
        internal static readonly InputTarget Target = new(new IntPtr(700), uint.MaxValue);
        internal override InputTarget TargetFromWindow(IntPtr window) => new(window, Target.Process);
        internal override IntPtr ForegroundWindow() => Target.Window;
        internal override IntPtr FocusedControl(InputTarget target) => Target.Window;
        internal override bool IsDesktopSwitcher(IntPtr window) => false;
        internal override bool IsOnScreen(Point point) => true;
        internal override bool IsDown(Keys key) => false;
    }

    private sealed class PausedDesktop(ManualResetEventSlim entered, ManualResetEventSlim resume)
        : Desktop
    {
        internal override bool IsDown(Keys key)
        {
            if (key == Keys.Escape)
            {
                entered.Set();
                resume.Wait(3000);
            }
            return false;
        }
    }

    private sealed class CoordinateDesktop : Desktop
    {
        internal static readonly IntPtr Cover = new(701);
        internal bool OnScreen { get; set; }
        internal int HitTests { get; private set; }

        internal override Point? ResolvePoint(InputTarget target, ClickCoordinate coordinate, int x, int y) => new Point(x, y);
        internal override bool IsOnScreen(Point point) => OnScreen;
        internal override bool CanClick(InputTarget target, Point point, out IntPtr topWindow)
        {
            HitTests++;
            topWindow = Cover;
            return false;
        }
        internal override string WindowTitle(IntPtr window) => window == Cover ? "测试遮挡窗口" : base.WindowTitle(window);
    }

    internal static void Run()
    {
        CheckLifecycle();
        CheckTickFault();
        CheckAdmissionTimeout();
        CheckGrid();
        CheckCoordinateGuard();
        CheckBatch();
        CheckWatchdogDuringBatch();
        CheckTriggerQueue();
        Console.WriteLine("M2-4 scheduler lifecycle, absolute grid, native batch recovery, concurrent bindings and short Hold passed.");
    }

    private static void CheckCoordinateGuard()
    {
        var desktop = new CoordinateDesktop();
        int clicks = 0;
        using var broker = new InputBroker(click: (_, _) => { clicks++; return true; });
        using var runtime = new MacroRuntimeManager(broker, autoStart: false, desktop: desktop);
        string? state = null, message = null;
        runtime.Completed += (_, result, report) => { state = result; message = report; };

        var step = new MacroStep { Kind = ActionKind.Click, Coordinate = ClickCoordinate.TargetWindow, X = 10, Y = 10 };
        Start(runtime, Recipe("offscreen fixture", step));
        runtime.TickAll();
        Check(state == "failed" && message == "鼠标位置超出所选坐标范围，宏已停止。" && desktop.HitTests == 0,
            "An off-screen coordinate did not report the bounds failure before hit-testing.");

        desktop.OnScreen = true;
        Start(runtime, Recipe("covered fixture", step));
        runtime.TickAll();
        Check(state == "failed" && message == "目标窗口不在最前或已被遮挡，宏已停止。" && desktop.HitTests == 1 && clicks == 0,
            "A covered target did not report the obstruction or prevent input.");
        Check(RunLog.RecentLines.Any(line => line.Contains("\tCoordinateGuard\tcovered fixture · (10, 10) · 顶层窗口：测试遮挡窗口")),
            "The coordinate guard did not log the window at the blocked point.");
        Console.WriteLine("Coordinate guard: off-screen and covered-target messages and window logging passed.");
    }

    internal static void CheckIdle()
    {
        using var runtime = new MacroRuntimeManager();
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        using var timeout = new ManualResetEventSlim();
        var wall = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan start = process.TotalProcessorTime;
        timeout.Wait(60000);
        double elapsed = wall.Elapsed.TotalSeconds;
        double cpu = (process.TotalProcessorTime - start).TotalSeconds;
        runtime.Dispose();
        Console.WriteLine($"Idle scheduler: {cpu:0.000}s CPU / {elapsed:0.000}s, {100 * cpu / elapsed:0.00}% of one core.");
        Check(cpu / elapsed < 0.01 && runtime.SchedulerJoined, "Idle scheduler consumed CPU or failed to join.");
    }

    internal static void CheckSleepNotification()
    {
        long now = 0;
        DateTime wall = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using var runtime = new MacroRuntimeManager(autoStart: false, desktop: new Desktop(),
            milliseconds: () => now, utcNow: () => wall);
        int notifications = 0;
        runtime.DriftCorrected += message =>
        {
            if (message.Contains("StallResume"))
                notifications++;
        };
        var first = Recipe("sleep notification A", new MacroStep { Kind = ActionKind.Wait, Milliseconds = 3000 });
        var second = Recipe("sleep notification B", new MacroStep { Kind = ActionKind.Wait, Milliseconds = 3000 });
        void Advance(long qpcMilliseconds, long wallMilliseconds)
        {
            now += qpcMilliseconds;
            wall = wall.AddMilliseconds(wallMilliseconds);
            runtime.TickAll();
        }

        Start(runtime, first);
        Start(runtime, second);
        Advance(0, 0);
        Advance(1000, 1000);
        runtime.NotifyResumed();
        Advance(90_000, 90_000);
        Check(runtime.RunningCount == 2 && notifications == 2, "A power resume was lost or shortened a concurrent wait.");
        Advance(1000, 1000);
        Check(runtime.RunningCount == 2 && notifications == 2, "A resume notification was processed twice.");
        Advance(1000, 1000);
        Check(!runtime.IsRunning && notifications == 2, "The two waits did not finish after their remaining duration.");
        foreach (var macro in new[] { first, second })
            Check(RunLog.RecentLines.Count(line => line.Contains($"\tStallResume\t{macro.Name} · 电源恢复事件")) == 1,
                "A resume did not produce exactly one log entry per run.");

        Start(runtime, first);
        Advance(0, 0);
        Advance(1000, 1000);
        Advance(1000, 1400);
        Advance(1000, 1000);
        Check(!runtime.IsRunning && notifications == 2, "Ordinary timing or a wall-clock correction reported a resume.");
        Console.WriteLine("Sleep notification: resume event rebases without shortening waits");
    }

    private static void CheckLifecycle()
    {
        using var ticked = new ManualResetEventSlim();
        using var idleDelay = new ManualResetEventSlim();
        int ticks = 0;
        bool work = false;
        var scheduler = new MacroScheduler(() => Volatile.Read(ref work) ? 1 : -1);
        scheduler.Tick += () => { Interlocked.Increment(ref ticks); ticked.Set(); };
        scheduler.Start();
        Check(!ticked.Wait(100) && Volatile.Read(ref ticks) == 0, "Idle scheduler ticked.");
        Volatile.Write(ref work, true);
        scheduler.Wake();
        Check(ticked.Wait(1000), "Scheduler did not wake.");
        scheduler.Dispose();
        int stopped = Volatile.Read(ref ticks);
        idleDelay.Wait(30);
        Check(scheduler.Joined && Volatile.Read(ref ticks) == stopped, "Disposed scheduler kept ticking.");
    }

    private static void CheckTickFault()
    {
        using var gate = new ManualResetEventSlim();
        int count = 0;
        using var scheduler = new MacroScheduler(() => 0);
        scheduler.Tick += () =>
        {
            if (Interlocked.Increment(ref count) == 1)
                throw new InvalidOperationException("fixture");
            gate.Set();
        };
        scheduler.TickFailed += _ => { };
        scheduler.Start();
        scheduler.Wake();
        Check(gate.Wait(1000) && count >= 2, "Scheduler did not survive a tick exception.");
        Check(scheduler.Invoke(() => 7) == 7, "Scheduler invoke failed after a tick exception.");

        using var blocked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var busy = new MacroScheduler(() => 1);
        busy.Tick += () => { blocked.Set(); release.Wait(3000); };
        busy.Start();
        try
        {
            Check(blocked.Wait(1000), "The timeout fixture did not block a tick.");
            try
            {
                _ = busy.Invoke(() => 7, TimeSpan.FromMilliseconds(150));
                throw new InvalidOperationException("A blocked scheduler accepted a request.");
            }
            catch (TimeoutException error)
            {
                Check(error.Message.Contains("150 毫秒"), "The timeout message did not use the actual deadline.");
                Console.WriteLine("Scheduler timeout message: " + error.Message);
            }
        }
        finally { release.Set(); }
    }

    private static void CheckGrid()
    {
        long now = 0;
        var clicks = new List<long>();
        using var runtime = new MacroRuntimeManager(new InputBroker(click: (_, _) => { clicks.Add(now); return true; }),
            autoStart: false, desktop: new Desktop(), milliseconds: () => now);
        var recipe = Recipe("grid", new MacroStep { Kind = ActionKind.Click, X = 10, Y = 10, Repeat = 100, Interval = 200 });
        Start(runtime, recipe);
        for (int i = 0; i < 100; i++)
        {
            now = i * 200;
            runtime.TickAll();
        }
        Check(clicks.SequenceEqual(Enumerable.Range(0, 100).Select(i => i * 200L)) && !runtime.IsRunning,
            "Repeat grid accumulated error.");

        clicks.Clear();
        now = 20000;
        int corrections = 0;
        runtime.DriftCorrected += _ => corrections++;
        Start(runtime, recipe);
        runtime.TickAll();
        now += 401;
        runtime.TickAll();
        now++;
        runtime.TickAll();
        Check(clicks.SequenceEqual(new[] { 20000L, 20401L }) && corrections == 1, "Late slots were replayed.");
        now = 20600;
        runtime.TickAll();
        Check(clicks.Last() == 20600, "Catch-up changed the grid origin.");
        runtime.StopAll();
    }

    private static void CheckAdmissionTimeout()
    {
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        using var runtime = new MacroRuntimeManager(desktop: new PausedDesktop(entered, resume));
        var current = Recipe("blocked tick", Wait());
        var abandoned = Recipe("timed-out request", Wait());
        runtime.StatusChanged += _message => { int ignored = runtime.RunningCount; };
        Start(runtime, current);
        try
        {
            Check(entered.Wait(1000), "The scheduler did not enter the blocked tick.");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            string? result = runtime.Start(Desktop.Target, IntPtr.Zero, Keys.None, abandoned, false,
                admissionTimeout: TimeSpan.FromMilliseconds(150));
            Check(result?.Contains("宏引擎无响应") == true && watch.ElapsedMilliseconds < 1500,
                "Start did not return while the worker held the runtime lock.");
            Console.WriteLine($"M2-5 admission timeout: returned after {watch.ElapsedMilliseconds} ms while tick was blocked.");
        }
        finally { resume.Set(); }
        Start(runtime, Recipe("queue drained", Wait()));
        Check(!runtime.RunningMacroIds.Contains(abandoned.Id), "An abandoned request started after the scheduler recovered.");
    }

    private static void CheckBatch()
    {
        var calls = new List<WindowsInput.Input[]>();
        bool partial = false;
        using var broker = new InputBroker(sendBatch: inputs =>
        {
            calls.Add(inputs);
            if (partial && inputs.Length > 1)
            {
                partial = false;
                return 1;
            }
            return inputs.Length;
        });
        using (broker.Batch())
        {
            for (int i = 0; i < 5; i++)
                broker.MoveTo(new Point(10 + i, 10));
            Check(calls.Count == 0, "An input bypassed the open batch.");
        }
        Check(calls.Count == 1 && calls[0].Length == 5, "Five same-tick actions did not share a native call.");

        using var runtime = new MacroRuntimeManager(broker, autoStart: false, desktop: new Desktop());
        var a = Recipe("A", Down(Keys.W), Wait());
        var b = Recipe("B", Down(Keys.E), Wait());
        var unrelated = Recipe("Unrelated", Wait());
        var states = new List<(Guid, string)>();
        runtime.Completed += (id, state, _) => states.Add((id, state));
        Start(runtime, a);
        Start(runtime, b);
        Start(runtime, unrelated);
        partial = true;
        runtime.TickAll();
        Check(states.Contains((a.Id, "failed")) && states.Contains((b.Id, "failed")) &&
            runtime.RunningMacroIds.SequenceEqual(new[] { unrelated.Id }), "Partial send stopped the wrong runs.");
        Check(!broker.HoldsKey(Keys.W) && !broker.HoldsKey(Keys.E), "Partial send left ownership behind.");
        Check(calls.Skip(1).Select(batch => batch.Length).SequenceEqual(new[] { 2, 1 }), "Unexpected input recovery batches.");
        var down = calls[1][0].Data.Keyboard;
        var released = calls[2][0].Data.Keyboard;
        Check((down.Flags & 8) != 0 && released.Scan == down.Scan && released.Flags == (down.Flags | 2),
            "Partial send did not release its accepted scan-code prefix.");
    }

    private static void CheckWatchdogDuringBatch()
    {
        long now = 0;
        using var released = new ManualResetEventSlim();
        using var broker = new InputBroker(milliseconds: () => Interlocked.Read(ref now), sendBatch: inputs =>
        {
            if (inputs.Length == 1 && (inputs[0].Data.Keyboard.Flags & 2) != 0)
                released.Set();
            return inputs.Length;
        });
        Check(broker.PressKey(Guid.NewGuid(), Keys.W), "Watchdog fixture could not hold a key.");
        using (broker.Batch())
        {
            Interlocked.Exchange(ref now, 15001);
            var watchdog = new Thread(broker.InspectHolds) { IsBackground = true };
            watchdog.Start();
            Check(released.Wait(1000) && watchdog.Join(1000), "An open batch blocked the watchdog's physical release.");
        }
        Check(!broker.HoldsKey(Keys.W), "Watchdog left an expired owner.");
    }

    private static void CheckTriggerQueue()
    {
        int starts = 0, stops = 0;
        Guid? current = null;
        using var router = new MacroTriggers(IntPtr.Zero, () => true, (_, _) => { starts++; current = Guid.NewGuid(); },
            _ => { }, _ => current, (_, _) => { stops++; current = null; return true; }, installHooks: false);
        var recipe = Recipe("hold", Wait());
        recipe.Trigger = new MacroTrigger { Kind = TriggerKind.Key, Key = Keys.W, Mode = TriggerMode.Hold };
        var down = new TriggerHooks.TriggerEvent(TriggerKind.Key, true, Keys.W);
        var up = new TriggerHooks.TriggerEvent(TriggerKind.Key, false, Keys.W);
        router.Configure([recipe], enabled: true);
        TriggerHooks.DispatchBatch([down, up], router.HandleInput);
        Check(starts == 0 && stops == 0 && current == null, "Short Hold produced an empty run.");

        recipe.Trigger.Mode = TriggerMode.Press;
        router.Configure([recipe], enabled: true);
        TriggerHooks.DispatchBatch([down, up], router.HandleInput);
        Check(starts == 1 && stops == 0, "Short Press was dropped.");
        current = null;
        recipe.Trigger.Mode = TriggerMode.Hold;
        Exception? failure = null;
        var writer = new Thread(() =>
        {
            try
            {
                for (int i = 0; i < 1000; i++)
                    router.Configure([recipe], (i & 1) == 0);
            }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        writer.Start();
        for (int i = 0; i < 50_000; i++)
        {
            _ = router.IsBound(down);
            router.HandleInput(down);
            router.HandleInput(up);
        }
        Check(writer.Join(3000) && failure == null, "Concurrent routing/configuration failed or blocked.");
    }

    private static MacroRecipe Recipe(string name, params MacroStep[] steps) =>
        new() { Name = name, Steps = steps.ToList() };
    private static MacroStep Down(Keys key) => new() { Kind = ActionKind.KeyDown, Key = key };
    private static MacroStep Wait() => new() { Kind = ActionKind.Wait, Milliseconds = 5000 };

    private static void Start(MacroRuntimeManager runtime, MacroRecipe recipe) =>
        Check(runtime.Start(Desktop.Target, IntPtr.Zero, Keys.None, recipe, false) == null, "Fixture start failed.");

    private static void Check(bool ok, string message)
    {
        if (!ok)
            throw new InvalidOperationException(message);
    }
}
