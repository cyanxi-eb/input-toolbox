using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Threading;

namespace KeyboardTyper;

internal sealed class MacroRuntimeManager : IDisposable
{
    private const int FocusTimeout = 800;
    private const int ReleaseTimeout = 3000;
    private readonly object gate = new();
    private readonly MacroScheduler? scheduler;
    private InputBroker.InputBatch? activeBatch;
    private readonly List<(Guid RunId, Action<bool> Report)> pendingReports = [];
    private readonly List<MacroRun> runs = [];
    private IReadOnlyList<Guid> runningIds = Array.Empty<Guid>();
    private readonly ConcurrentDictionary<Guid, string> watchedOwners = new();
    private readonly InputBroker broker;
    private readonly Desktop desktop;
    private readonly Func<long>? milliseconds;
    private readonly Func<DateTime> utcNow;
    private int maxConcurrentRuns;
    private int resumeGeneration;
    private bool ticking, disposed;

    internal MacroRuntimeManager(InputBroker? broker = null, bool autoStart = true, Desktop? desktop = null,
        Func<long>? milliseconds = null, Func<DateTime>? utcNow = null)
    {
        this.broker = broker ?? new InputBroker();
        this.desktop = desktop ?? new Desktop();
        this.milliseconds = milliseconds;
        this.utcNow = utcNow ?? (() => DateTime.UtcNow);
        maxConcurrentRuns = AppSettings.Current.MaxConcurrentRuns;
        this.broker.ConfigureWatchdog(AppSettings.Current.StallSeconds * 1000 + 5000);
        this.broker.HoldExpired += OnHoldExpired;
        if (autoStart)
        {
            scheduler = new MacroScheduler(() => IsRunning ? 1 : -1);
            scheduler.Tick += TickAll;
            scheduler.TickFailed += OnSchedulerFault;
            scheduler.Start();
        }
    }

    internal event Action<string>? StatusChanged;
    internal event Action<string>? Finished;
    internal event Action<Guid, string, string>? Completed;
    internal event Action<Guid, int, string>? ProgressChanged;
    internal event Action<string>? DriftCorrected;
    internal ISynchronizeInvoke? Sync { get; set; }
    internal void ConfigureSettings()
    {
        lock (gate)
        {
            var settings = AppSettings.Current;
            maxConcurrentRuns = settings.MaxConcurrentRuns;
            broker.ConfigureWatchdog(settings.StallSeconds * 1000 + 5000);
            PowerGuard.Reapply(settings.PreventSleep, settings.KeepScreenOn);
        }
    }

    internal bool SchedulerJoined => scheduler?.Joined ?? true;
    internal void NotifyResumed() => Interlocked.Increment(ref resumeGeneration);

    private void Raise(Action callback)
    {
        var sync = Sync;
        if (sync is null || !sync.InvokeRequired)
            callback();
        else
        {
            try { sync.BeginInvoke(callback, Array.Empty<object>()); }
            catch (InvalidOperationException)
            {
                // The UI handle may be destroyed during app shutdown.
            }
        }
    }
    internal int RunningCount => RunningMacroIds.Count;
    internal bool IsRunning => RunningCount != 0;
    internal IReadOnlyList<Guid> RunningMacroIds => Volatile.Read(ref runningIds);
    private void PublishRunningIds() => Volatile.Write(ref runningIds, runs.Select(run => run.Id).ToArray());

    private void OnSchedulerFault(Exception error)
    {
        RunLog.Write("SchedulerFault", error.GetType().Name);
        Raise(() => DriftCorrected?.Invoke($"SchedulerFault · {error.GetType().Name}"));
        lock (gate)
            StopAll();
    }

    private void OnHoldExpired(Guid owner, string message) => watchedOwners.TryUpdate(owner, message, "");

    // Keep target and keyboard state checks in the desktop runtime, with a substitute for deterministic scheduler tests.
    internal class Desktop
    {
        internal virtual InputTarget TargetFromWindow(IntPtr window) => WindowsInput.TargetFromWindow(window);
        internal virtual IntPtr ForegroundWindow() => WindowsInput.GetForegroundWindow();
        internal virtual IntPtr FocusedControl(InputTarget target) => WindowsInput.FocusedControl(target.Window, target.Process);
        internal virtual bool IsDesktopSwitcher(IntPtr window) => WindowsInput.IsDesktopSwitcher(window);
        internal virtual bool IsOnScreen(Point point) => WindowsInput.IsOnScreen(point);
        internal virtual Point? ResolvePoint(InputTarget target, ClickCoordinate coordinate, int x, int y) =>
            WindowsInput.ResolvePoint(target, coordinate, x, y);
        internal virtual bool CanClick(InputTarget target, Point point, out IntPtr topWindow) =>
            WindowsInput.CanClick(target, point, out topWindow);
        internal virtual string WindowTitle(IntPtr window) => WindowsInput.WindowTitle(window, "未知窗口");
        internal virtual bool IsDown(Keys key) => WindowsInput.IsDown(key);
    }

    internal string? Start(InputTarget target, IntPtr toolbox, Keys triggerKey, MacroRecipe macro, bool pinFocus,
        bool requireLock = false, string? source = null, TimeSpan? admissionTimeout = null)
    {
        const int pending = 0, admitted = 1, abandoned = 2;
        int admission = pending;
        bool Commit() => Interlocked.CompareExchange(ref admission, admitted, pending) == pending;
        string? Admit()
        {
            lock (gate)
                return Volatile.Read(ref admission) == abandoned
                    ? "宏启动请求已超时。"
                    : StartLocked(target, toolbox, triggerKey, macro, pinFocus, requireLock, source, Commit);
        }

        try { return scheduler is null ? Admit() : scheduler.Invoke(Admit, admissionTimeout); }
        catch (ObjectDisposedException) { return Reject("宏引擎已关闭。"); }
        catch (TimeoutException)
        {
            return Interlocked.CompareExchange(ref admission, abandoned, pending) == admitted
                ? null : Reject("宏引擎无响应，请重启工具。");
        }
    }

    private string? StartLocked(InputTarget target, IntPtr toolbox, Keys triggerKey, MacroRecipe macro, bool pinFocus,
        bool requireLock, string? source, Func<bool> commit)
    {
        if (disposed)
            return Reject("宏引擎已关闭。");
        if (macro.Validate() is string validation)
            return Reject(validation);
        if (RunningCount >= maxConcurrentRuns)
            return Reject($"当前 {RunningCount} 个宏在运行，已达上限（{maxConcurrentRuns} 个），请先停止宏或调高上限。");
        if (runs.Any(run => run.Id == macro.Id))
            return Reject("这个宏已在运行。");

        bool startsWithInput = NeedsInitialTarget(macro, requireLock);
        IntPtr focus = IntPtr.Zero;
        if (startsWithInput)
        {
            var current = desktop.TargetFromWindow(target.Window);
            if (target.Process == 0 || target.Process != current.Process ||
                target.Process == WindowsInput.GetCurrentProcessId() || desktop.IsDesktopSwitcher(target.Window))
            {
                return Reject("请先点选目标窗口。");
            }
            if (toolbox != IntPtr.Zero)
            {
                if (!WindowsInput.SetForegroundWindow(target.Window))
                {
                    return Reject("未能切回目标。可切到目标窗口后按快捷键。");
                }
            }
            else if (pinFocus)
            {
                focus = desktop.FocusedControl(target);
            }
        }

        var run = new MacroRun(macro, target, toolbox, triggerKey, pinFocus, focus,
            startsWithInput, requireLock || macro.LockTarget || pinFocus, utcNow(), milliseconds)
            { ResumeGeneration = Volatile.Read(ref resumeGeneration) };
        var settings = AppSettings.Current;
        PowerGuard.Acquire(settings.PreventSleep, settings.KeepScreenOn);
        if (!commit())
        {
            PowerGuard.Release();
            run.Dispose();
            return "宏启动请求已超时。";
        }
        AddLane(run, run.Root);
        runs.Add(run);
        PublishRunningIds();
        source ??= triggerKey == Keys.None ? "手动" : "快捷键";
        RunLog.Write("RunStart", $"{macro.Name} · {source} · 目标进程 PID {(target.Process == 0 ? "未绑定" : target.Process.ToString())}");
        Raise(() => StatusChanged?.Invoke($"正在运行 {macro.Name} · Ctrl+Alt+Q 急停或按住 Esc"));
        scheduler?.Wake();
        return null;
    }

    internal static bool NeedsInitialTarget(MacroRecipe macro, bool requireBoundTarget = false)
    {
        foreach (var step in macro.Steps)
        {
            if (step.Kind == ActionKind.Launch || (!requireBoundTarget && step.Kind == ActionKind.Click && step.Coordinate == ClickCoordinate.Screen))
                return false;
            if (NeedsTarget(step) || (step.Kind == ActionKind.Parallel &&
                step.Lanes?.Any(lane => lane.Any(NeedsTarget)) == true))
                return true;
        }
        return false;
    }

    internal static IReadOnlyList<string> Diagnose(MacroRecipe macro, InputTarget target)
    {
        var issues = new List<string>();
        if (macro.Validate() is string validation)
            return [validation];
        if (NeedsInitialTarget(macro) && (target.Window == IntPtr.Zero || target.Process == 0))
            issues.Add("这个宏需要目标窗口，请先绑定或点选目标。");
        var variables = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in macro.Steps.SelectMany(step => step.Kind == ActionKind.Parallel
            ? step.Lanes!.SelectMany(lane => lane) : new[] { step }))
        {
            if (step.Kind == ActionKind.Launch && !File.Exists(step.Executable))
                issues.Add($"找不到要启动的应用：{Path.GetFileName(step.Executable)}。");
            if (step.Kind == ActionKind.Text && step.Variable is string variable &&
                !variables.Contains(variable))
                issues.Add($"文字动作引用了尚未生成的变量：{variable}。");
            if (step.Kind == ActionKind.Ai && step.Variable is string outputVariable)
                variables.Add(outputVariable);
            if (step.IsPointer && step.Coordinate == ClickCoordinate.Screen &&
                !WindowsInput.IsOnScreen(new Point(step.X, step.Y)))
                issues.Add($"屏幕坐标 ({step.X}, {step.Y}) 不在当前显示器范围内。");
            if (step.Kind == ActionKind.Drag && step.Coordinate == ClickCoordinate.Screen &&
                !WindowsInput.IsOnScreen(new Point(step.FromX, step.FromY)))
                issues.Add($"拖拽起点 ({step.FromX}, {step.FromY}) 不在当前显示器范围内。");
        }
        return issues.Distinct(StringComparer.Ordinal).ToArray();
    }

    private string Reject(string message)
    {
        Raise(() => StatusChanged?.Invoke(message));
        return message;
    }

    private static bool NeedsInput(ActionKind kind) => kind is ActionKind.Text or ActionKind.Keys
        or ActionKind.KeyDown or ActionKind.KeyUp or ActionKind.Click or ActionKind.Move or ActionKind.MouseDown
        or ActionKind.MouseUp or ActionKind.Wheel or ActionKind.Drag;
    private static bool NeedsTarget(MacroStep step) => step.IsKeyAction || step.Kind == ActionKind.Text ||
        step.IsPointer && step.Coordinate != ClickCoordinate.Screen;

    internal void TickAll()
    {
        lock (gate)
        {
            if (ticking || disposed || !IsRunning)
                return;
            ticking = true;
            try
            {
                // A macro can hold Esc itself. Ctrl+Alt+Q still stops it during that hold.
                if (desktop.IsDown(Keys.Escape) && !broker.HoldsKey(Keys.Escape))
                {
                    StopAll();
                    return;
                }

                using (var batch = broker.Batch())
                {
                    activeBatch = batch;
                    int generation = Volatile.Read(ref resumeGeneration);
                    foreach (var run in runs.ToArray())
                    {
                        if (!runs.Contains(run))
                            continue;
                        batch.RunId = run.RunId;
                        try { Advance(run, generation); }
                        catch (Exception) { Stop(run, broker.TakeFault() ?? "宏内部错误。"); }
                    }
                }
                FinishBatch();
            }
            finally
            {
                activeBatch = null;
                pendingReports.Clear();
                ticking = false;
            }
        }
    }

    private void FinishBatch()
    {
        var failedRuns = activeBatch!.FailedRuns;
        activeBatch = null;
        foreach (var (runId, report) in pendingReports)
            report(failedRuns.Contains(runId));

        foreach (var run in runs.ToArray())
            if (failedRuns.Contains(run.RunId))
                Stop(run, "注入被系统拒绝。");
    }

    private void AddLane(MacroRun current, MacroLane lane)
    {
        watchedOwners.TryAdd(lane.Owner, "");
        watchedOwners.TryAdd(lane.GestureOwner, "");
        current.Lanes.Add(lane);
    }

    private bool ReleaseLane(MacroLane lane)
    {
        watchedOwners.TryRemove(lane.Owner, out _);
        watchedOwners.TryRemove(lane.GestureOwner, out _);
        return broker.ReleaseOwner(lane.GestureOwner) & broker.ReleaseOwner(lane.Owner);
    }

    private void Advance(MacroRun current, int generation)
    {
        bool powerResumed = generation != current.ResumeGeneration;
        current.ResumeGeneration = generation;
        var (now, sleepMs) = current.SampleTime(utcNow(), powerResumed);
        bool resumed = powerResumed || sleepMs > 0;
        if (resumed)
        {
            string reason = powerResumed ? "电源恢复事件" : $"睡眠特征间隔 {sleepMs / 1000.0:0.0} 秒";
            RunLog.Write("StallResume", $"{current.Name} · {reason} · 从原进度继续");
            Raise(() => DriftCorrected?.Invoke($"{current.Name} · StallResume · 从原进度继续运行。"));
        }
        long? sample = current.Counter?.Latest;
        if (sample.HasValue)
            current.CounterSample = sample;
        foreach (var lane in current.Lanes.ToArray())
        {
            if (!runs.Contains(current))
                return;
            AdvanceLane(current, lane, now, sample, resumed);
        }
    }

    private void AdvanceLane(MacroRun current, MacroLane lane, long now, long? sample, bool resumed)
    {
        broker.Touch(lane.Owner);
        broker.Touch(lane.GestureOwner);
        string fault = watchedOwners[lane.Owner];
        if (fault.Length == 0)
            fault = watchedOwners[lane.GestureOwner];
        if (fault.Length != 0)
        {
            RunLog.Write("HoldReleased", $"{current.Name} · {fault}");
            Stop(current, fault);
            return;
        }

        bool needsCounter = lane.WaitingOnCounter || (!lane.Cursor.Done && lane.UsesCounterTime(lane.Cursor.Current));
        lane.Clock.Tick(now, sample, needsCounter, resumed: resumed);
        if (lane.Clock.StallStopped)
            RunLog.Write("StallStop", $"{current.Name} · 实测 {lane.Clock.LastHeartbeatGap} ms 无心跳（固定阈值 {lane.Clock.HeartbeatLimitMs} ms）");
        if (lane.Clock.Error is string clockError)
        {
            Stop(current, clockError);
            return;
        }
        if (lane.Parent is null && (lane.LastReportedStep != lane.Cursor.Index || now >= lane.NextReport))
        {
            lane.LastReportedStep = lane.Cursor.Index;
            lane.NextReport = now + 250;
            string clock = lane.Clock.Ready ? $"{lane.Clock.Position:0.##} {current.Timing.Unit}" : "等待外部时钟";
            int index = lane.Cursor.Index;
            Raise(() => ProgressChanged?.Invoke(current.Id, index,
                $"第 {Math.Min(index + 1, current.StepCount)} / {current.StepCount} 步 · {clock}"));
            if (!runs.Contains(current))
                return;
        }

        if (current.Strict && current.Locked && lane.Launch is null && !CheckForeground(current, lane, now))
            return;

        // Keep ticking the parent during the join, including external counter heartbeats.
        if (lane.Parallel is not null)
            return;

        if (lane.Launch is not null || lane.Ai is not null)
        {
            CompletePending(current, lane, now);
            return;
        }

        if ((needsCounter && !lane.Clock.Ready) || lane.Clock.Position < lane.Clock.Due || now < lane.HostWaitUntil)
            return;

        if (lane.WaitScheduled)
        {
            lane.WaitScheduled = false;
            lane.WaitingOnCounter = false;
            lane.MaxLate = Math.Max(lane.MaxLate, lane.Clock.LateBy);
            if (current.Timing.Kind != ClockKind.CounterFile &&
                lane.Clock.LateBy * 1000 / current.Timing.PerSecond > 250)
                lane.Clock.Rebase();
        }

        if (lane.Cursor.Done)
        {
            CompleteLane(current, lane);
            return;
        }

        var step = lane.Cursor.Current;
        if (NeedsInput(step.Kind) && now < lane.SendAt)
            return;
        if (!lane.CursorMoved && (broker.ForeignModifiersDown(desktop.IsDown) ||
            (current.TriggerKey != Keys.None && desktop.IsDown(current.TriggerKey))))
        {
            if (now - lane.StartedAt >= ReleaseTimeout)
                Stop(current, "触发按键仍处于按下状态。");
            return;
        }
        for (int i = 0; i < 32 && !lane.Cursor.Done &&
            lane.Cursor.Current.Kind is ActionKind.LoopStart or ActionKind.LoopEnd; i++)
        {
            lane.CursorMoved = true;
            lane.Cursor.Advance();
        }
        if (lane.Cursor.Done)
        {
            CompleteLane(current, lane);
            return;
        }
        step = lane.Cursor.Current;
        if ((lane.UsesCounterTime(step) && !lane.Clock.Ready) ||
            step.Kind is ActionKind.LoopStart or ActionKind.LoopEnd ||
            (NeedsInput(step.Kind) && now < lane.SendAt))
            return;

        if (NeedsInput(step.Kind))
        {
            if (NeedsTarget(step))
            {
                if (!current.Locked || (!current.Strict && !step.IsPointer))
                {
                    var active = desktop.TargetFromWindow(desktop.ForegroundWindow());
                    if (active.Window == current.Toolbox && !lane.CursorMoved && now - lane.StartedAt < FocusTimeout)
                        return;
                    if (active.Window == IntPtr.Zero || active.Process == 0 ||
                        active.Process == WindowsInput.GetCurrentProcessId() || desktop.IsDesktopSwitcher(active.Window))
                    {
                        Stop(current, "没有可接收输入的目标窗口。");
                        return;
                    }
                    if (current.Locked && current.Target.Window != active.Window)
                        current.ForegroundChanges++;
                    current.Target = active;
                    current.Locked = true;
                }
                if (current.Strict && !CheckForeground(current, lane, now))
                    return;
            }
            bool releasing = lane.PendingRelease || step.Kind is ActionKind.KeyUp or ActionKind.MouseUp;
            if (!releasing && broker.ForeignModifiersDown(desktop.IsDown))
            {
                // Give the user time to release a shortcut that may be starting another macro.
                lane.ModifiersBlockedSince ??= now;
                if (now - lane.ModifiersBlockedSince.Value >= ReleaseTimeout)
                    Stop(current, "检测到修饰键按住，宏已停止。");
                return;
            }
            lane.ModifiersBlockedSince = null;
        }

        lane.CursorMoved = true;
        switch (step.Kind)
        {
            case ActionKind.Parallel:
                lane.Parallel = step;
                foreach (var steps in step.Lanes!)
                {
                    var child = new MacroLane(steps, current.Timing, now, lane);
                    child.Clock.Tick(now, current.CounterSample, requireCounter: false);
                    AddLane(current, child);
                }
                return;
            case ActionKind.Launch:
                StartApplication(current, lane, step.Executable!, now);
                return;
            case ActionKind.Ai:
                lane.Ai = OllamaClient.Generate(step.Model!, step.Prompt!, current.Cancel.Token);
                lane.PendingSince = now;
                return;
            case ActionKind.Wait:
                if (step.Unit == TimeUnit.Milliseconds && current.Timing.Kind == ClockKind.CounterFile)
                    lane.HostWaitUntil = now + step.Duration;
                else
                    lane.Clock.Wait(step.Unit == TimeUnit.Clock ? step.Duration :
                        step.Duration * current.Timing.PerSecond / 1000.0);
                lane.WaitingOnCounter = lane.UsesCounterTime(step);
                lane.WaitScheduled = true;
                break;
            case var input when NeedsInput(input):
                if (!Send(current, lane, step, now))
                    return;
                // Adjacent plain key-downs (or key-ups) with no intervening wait
                // represent one gesture. Keep their order in the same input batch.
                if (step.Modifiers == 0 && step.Kind is ActionKind.KeyDown or ActionKind.KeyUp)
                    for (int grouped = 1; grouped < 32 && lane.Cursor.Next is { Modifiers: 0 } next && next.Kind == step.Kind; grouped++)
                    {
                        lane.Cursor.Advance();
                        if (!Send(current, lane, next, now))
                            return;
                    }
                AdvanceSendAt(lane, now, current.StepInterval);
                break;
        }
        lane.Cursor.Advance();
        lane.GestureDue = 0;
        lane.Segment = 0;
        lane.ScheduleIndex = 0;
        lane.Offset = 0;
        lane.StepText = null;
        if (lane.Cursor.Done && !lane.WaitScheduled)
            CompleteLane(current, lane);
    }

    private void CompleteLane(MacroRun current, MacroLane lane)
    {
        if (lane.Parent is not MacroLane parent)
        {
            Stop(current, "已完成。", "succeeded");
            return;
        }
        if (!ReleaseLane(lane))
        {
            Stop(current, broker.TakeFault() ?? "无法释放并行轨的输入。");
            return;
        }
        lane.Done = true;
        current.MaxLate = Math.Max(current.MaxLate, lane.MaxLate);
        lane.Dispose();
        current.Lanes.Remove(lane);
        if (current.Lanes.Any(other => other.Parent == parent))
            return;

        parent.Parallel = null;
        parent.Clock.Rebase();
        parent.Cursor.Advance();
        if (parent.Cursor.Done)
            CompleteLane(current, parent);
    }

    private bool CheckForeground(MacroRun current, MacroLane lane, long now)
    {
        var active = desktop.TargetFromWindow(desktop.ForegroundWindow());
        if (active.Window == current.Target.Window && active.Process == current.Target.Process)
            return true;
        if (!lane.CursorMoved && active.Window == current.Toolbox && now - lane.StartedAt < FocusTimeout)
            return false;
        Stop(current, "目标窗口已切换，宏已停止。");
        return false;
    }

    private bool Send(MacroRun current, MacroLane lane, MacroStep step, long now)
    {
        if (!step.IsPointer)
        {
            IntPtr focus = desktop.FocusedControl(current.Target);
            if (current.PinFocus && current.Focus == IntPtr.Zero)
                current.Focus = focus;
            if (lane.Offset == 0)
                lane.StepFocus = focus;
            if (focus == IntPtr.Zero || focus != lane.StepFocus || (current.PinFocus && focus != current.Focus))
            {
                if (focus == IntPtr.Zero && lane.Cursor.Index == 0 && now - lane.StartedAt < FocusTimeout)
                    return false;
                Stop(current, "输入焦点不可用或已切换，宏已停止。");
                return false;
            }
        }

        bool sent;
        if (step.Kind == ActionKind.Text)
        {
            if (lane.StepText is null)
            {
                string? text = step.Text;
                if (!string.IsNullOrEmpty(step.Variable) && !current.Variables.TryGetValue(step.Variable!, out text))
                {
                    Stop(current, $"变量 {step.Variable} 尚无内容。");
                    return false;
                }
                lane.StepText = text!.Replace("\r\n", "\r").Replace('\n', '\r');
            }
            sent = broker.Text(lane.StepText, ref lane.Offset);
            if (sent && lane.Offset < lane.StepText.Length)
                return false;
        }
        else
        {
            sent = SendGesture(current, lane, step, now);
            if (broker.TakeFault() is string fault)
            {
                Stop(current, fault);
                return false;
            }
            return sent;
        }
        if (!sent)
            Stop(current, broker.TakeFault() ?? "Windows 拒绝发送文字。");
        return sent;
    }

    private bool SendGesture(MacroRun current, MacroLane lane, MacroStep step, long now)
    {
        if (lane.Position(step, current.Elapsed()) < lane.GestureDue)
            return false;
        Point point = default;
        if (step.IsPointer && !step.UsesCurrentPointer && !TryPoint(current, step, step.X, step.Y, out point))
            return false;

        var owner = lane.Owner;
        switch (step.Kind)
        {
            case ActionKind.KeyDown:
            case ActionKind.KeyUp:
                return broker.SetChord(owner, step.Modifiers, step.Key, step.Kind == ActionKind.KeyDown);
            case ActionKind.MouseDown:
                return (step.UsesCurrentPointer || broker.MoveTo(point)) && (broker.PressButton(owner, step.Button) || broker.HoldsButton(step.Button));
            case ActionKind.MouseUp:
                return (step.UsesCurrentPointer || broker.MoveTo(point)) && broker.ReleaseButton(owner, step.Button);
            case ActionKind.Wheel:
                return broker.MoveTo(point) && broker.Wheel(step.Delta);
            case ActionKind.Drag:
            case ActionKind.Move:
                return MovePointer(current, lane, step, point, now);
            case ActionKind.Keys:
            case ActionKind.Click:
                return TapOrHold(current, lane, step, step.UsesCurrentPointer ? null : point);
            default:
                Stop(current, "无法执行此输入动作。");
                return false;
        }
    }

    private bool MovePointer(MacroRun current, MacroLane lane, MacroStep step, Point point, long now)
    {
        if (step.Kind == ActionKind.Move && step.Duration == 0)
            return broker.MoveTo(point);
        if (lane.Segment == 0)
        {
            lane.MotionStart = Cursor.Position;
            if (step.Kind == ActionKind.Drag &&
                (!TryPoint(current, step, step.FromX, step.FromY, out lane.MotionStart) ||
                !broker.MoveTo(lane.MotionStart) || !broker.PressButton(lane.GestureOwner, ClickButton.Left)))
                return false;
            lane.MotionOrigin = lane.Position(step, now);
        }
        else
        {
            var from = lane.MotionStart;
            double fraction = lane.Segment / 10.0;
            var next = new Point((int)Math.Round(from.X + (point.X - (double)from.X) * fraction),
                (int)Math.Round(from.Y + (point.Y - (double)from.Y) * fraction));
            if (!ValidPoint(current, step, next) || !broker.MoveTo(next))
                return false;
            if (lane.Segment == 10)
                return step.Kind == ActionKind.Move || broker.ReleaseButton(lane.GestureOwner, ClickButton.Left);
        }
        lane.Segment++;
        lane.GestureDue = lane.MotionOrigin + lane.Delay(step, step.Duration) * lane.Segment / 10;
        return false;
    }

    private string? HeldInput(MacroStep step)
    {
        if (step.Kind == ActionKind.Click)
            return broker.HoldsButton(step.Button) ? MacroStep.ButtonName(step.Button) : null;
        return broker.HoldsKey(step.Key) ? Hotkey.KeyName(step.Key) : null;
    }

    private bool TapOrHold(MacroRun current, MacroLane lane, MacroStep step, Point? point)
    {
        double position = lane.Position(step, current.Elapsed());
        double period = lane.Delay(step, step.Interval) + lane.Delay(step, step.Hold);
        if (!lane.PendingRelease)
        {
            if (lane.ScheduleIndex == 0)
                lane.ScheduleOrigin = position;
            else if (period > 0 && position - lane.GestureDue >= period)
            {
                long target = Math.Min(step.Repeat - 1, (long)((position - lane.ScheduleOrigin) / period));
                long skipped = Math.Max(0, target - lane.ScheduleIndex);
                lane.ScheduleIndex = target;
                current.SkippedRepeats += skipped;
                long now = current.Elapsed();
                if (skipped > 0 && (current.LastDriftReport == null || now - current.LastDriftReport.Value >= 1000))
                {
                    current.LastDriftReport = now;
                    double late = Math.Max(0, position - lane.GestureDue);
                    string unit = lane.UsesCounterTime(step) ? current.Timing.Unit : "ms";
                    RunLog.Write("DriftCorrect", $"{current.Name} · 第 {lane.Cursor.Index + 1} 步 · 跳过 {skipped} 次重复 · 累计跳过 {current.SkippedRepeats} 次 · 当前偏差 {late:0.##} {unit}");
                    Raise(() => DriftCorrected?.Invoke($"{current.Name} · DriftCorrect · 跳过 {skipped} 次重复。"));
                }
            }
        }
        if (lane.PendingRelease)
        {
            if (!broker.ReleaseOwner(lane.GestureOwner))
                return false;
            lane.PendingRelease = false;
        }
        else if (HeldInput(step) is string held)
        {
            Stop(current, $"第 {lane.Cursor.Index + 1} 步不会生效：{held}已被宏按住，请先添加松开动作。");
            return false;
        }
        else if (step.Hold > 0)
        {
            bool pressed = step.IsKeyAction ? broker.SetChord(lane.GestureOwner, step.Modifiers, step.Key, true) :
                (point is not Point positionToMove || broker.MoveTo(positionToMove)) && broker.PressButton(lane.GestureOwner, step.Button);
            if (pressed)
            {
                lane.PendingRelease = true;
                lane.GestureDue = lane.Position(step, current.Elapsed()) + lane.Delay(step, step.Hold);
            }
            return false;
        }
        else if (!(step.IsKeyAction ? broker.TapKeys(lane.GestureOwner, step.Modifiers, step.Key)
            : broker.TapButton(lane.GestureOwner, point, step.Button)))
            return false;

        if (step.Kind == ActionKind.Click && !current.Locked && point is Point positionClicked)
        {
            current.Target = WindowsInput.TargetFromPoint(positionClicked);
            current.Locked = current.Target.Window != IntPtr.Zero && !desktop.IsDesktopSwitcher(current.Target.Window);
        }
        if (++lane.ScheduleIndex >= step.Repeat)
            return true;
        lane.GestureDue = lane.ScheduleOrigin + lane.ScheduleIndex * period;
        return false;
    }

    private bool TryPoint(MacroRun current, MacroStep step, int x, int y, out Point point)
    {
        var resolved = desktop.ResolvePoint(current.Target, step.Coordinate, x, y);
        point = resolved.GetValueOrDefault();
        if (resolved.HasValue)
            return ValidPoint(current, step, point);
        Stop(current, "无法读取目标窗口位置，宏已停止。");
        return false;
    }

    private bool ValidPoint(MacroRun current, MacroStep step, Point point)
    {
        if (!desktop.IsOnScreen(point))
        {
            Stop(current, "鼠标位置超出所选坐标范围，宏已停止。");
            return false;
        }
        if (step.Coordinate == ClickCoordinate.Screen || desktop.CanClick(current.Target, point, out var topWindow))
            return true;
        RunLog.Write("CoordinateGuard", $"{current.Name} · ({point.X}, {point.Y}) · 顶层窗口：{desktop.WindowTitle(topWindow)}");
        Stop(current, "目标窗口不在最前或已被遮挡，宏已停止。");
        return false;
    }

    private void StartApplication(MacroRun current, MacroLane lane, string executable, long now)
    {
        try
        {
            lane.LaunchParent = WindowsInput.GetForegroundWindow();
            lane.LaunchActivationAttempted = false;
            lane.Launch = Process.Start(new ProcessStartInfo(executable)
            {
                WorkingDirectory = Path.GetDirectoryName(executable),
                UseShellExecute = false,
            }) ?? throw new InvalidOperationException();
            lane.PendingSince = now;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException
            or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            Stop(current, "无法打开应用。请检查文件和权限。");
        }
    }

    private void CompletePending(MacroRun current, MacroLane lane, long now)
    {
        if (lane.Ai is Task<string> ai)
        {
            if (!ai.IsCompleted)
            {
                if (now - lane.PendingSince >= 90_000)
                    Stop(current, "本机 AI 响应超时。");
                return;
            }
            if (ai.Status != TaskStatus.RanToCompletion)
            {
                // Observe the fault without exposing prompt or transport details in the log.
                _ = ai.Exception;
                Stop(current, "本机 AI 请求失败。请检查 Ollama 和模型。");
                return;
            }
            current.Variables[lane.Cursor.Current.Variable!] = ai.Result;
            lane.Ai = null;
        }
        else
        {
            var process = lane.Launch!;
            if (now - lane.PendingSince >= 10000)
            {
                Stop(current, "应用未在 10 秒内取得前台窗口。");
                return;
            }
            try
            {
                process.Refresh();
                if (process.HasExited)
                {
                    Stop(current, "启动的进程在窗口就绪前已退出。");
                    return;
                }

                var foreground = desktop.TargetFromWindow(desktop.ForegroundWindow());
                if (foreground.Process != (uint)process.Id || foreground.Window == IntPtr.Zero)
                {
                    var candidate = process.MainWindowHandle;
                    if (!lane.LaunchActivationAttempted && foreground.Window == lane.LaunchParent &&
                        candidate != IntPtr.Zero)
                    {
                        lane.LaunchActivationAttempted = true;
                        WindowsInput.SetForegroundWindow(candidate);
                    }
                    return;
                }
                current.Target = foreground;
                current.Locked = true;
                process.Dispose();
                lane.Launch = null;
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException)
            {
                Stop(current, "无法确认启动的应用窗口。");
                return;
            }
        }
        lane.Clock.Rebase();
        lane.Cursor.Advance();
        AdvanceSendAt(lane, now, current.StepInterval);
        if (lane.Cursor.Done)
            CompleteLane(current, lane);
    }

    /// <summary>
    /// Advances the next input deadline on a fixed cadence grid instead of measuring a full
    /// interval from whenever the scheduler tick happened to run. A late tick skips to the
    /// next future slot (missed slots are not replayed in a burst), so jitter never accumulates.
    /// </summary>
    internal static void AdvanceSendAt(MacroLane lane, long now, int interval)
    {
        if (interval <= 0)
        {
            lane.SendAt = now;
            return;
        }
        if (lane.PaceOrigin == 0)
            lane.PaceOrigin = now;
        long next = lane.SendAt > 0 ? lane.SendAt + interval : lane.PaceOrigin + interval;
        if (next <= now)
        {
            long slots = (now - lane.PaceOrigin) / interval + 1;
            next = lane.PaceOrigin + slots * interval;
        }
        lane.SendAt = next;
    }

    internal Guid? FindRunId(Guid macroId)
    {
        lock (gate) return runs.Find(run => run.Id == macroId)?.RunId;
    }

    internal bool StopRun(Guid macroId, Guid? runId = null)
    {
        lock (gate)
        {
            var current = runs.Find(run => run.Id == macroId && (runId == null || run.RunId == runId));
            if (current == null)
                return false;
            Stop(current, "已取消。", "cancelled");
            return true;
        }
    }

    internal void StopAll()
    {
        lock (gate)
            foreach (var run in runs.ToArray())
                Stop(run, "已取消。", "cancelled");
    }

    internal string EmergencyStop()
    {
        lock (gate)
        {
            StopAll();
            bool released = broker.ReleaseAll();
            string? fault = broker.TakeFault();
            return released ? "已急停。" : fault ?? "无法释放全部输入。";
        }
    }

    internal void Cancel() => StopAll();

    private void Stop(MacroRun current, string message, string state = "failed")
    {
        if (!runs.Remove(current))
            return;
        PublishRunningIds();
        PowerGuard.Release();
        Guid priorRun = activeBatch?.RunId ?? Guid.Empty;
        if (activeBatch != null)
            activeBatch.RunId = current.RunId;
        bool released = true;
        foreach (var lane in current.Lanes)
            released &= ReleaseLane(lane);
        if (activeBatch != null)
            activeBatch.RunId = priorRun;
        string? fault = broker.TakeFault();
        try
        {
            current.Dispose();
        }
        catch (Exception)
        {
            fault ??= "停止宏时发生内部错误。";
        }
        if (!released || fault != null)
        {
            message = fault ?? "无法释放全部输入。";
            state = "failed";
        }
        double maxLate = Math.Max(current.MaxLate, current.Lanes.Max(lane => lane.MaxLate));
        double durationSeconds = current.Elapsed() / 1000.0;
        string summary = $"{current.Name} · 第 {Math.Min(current.Root.Cursor.Index + 1, current.StepCount)} / {current.StepCount} 步" +
            $" · 已处理 {current.Root.Cursor.Completed} 次 · {durationSeconds:0.0} 秒" +
            (current.ForegroundChanges == 0 ? "" : $" · 切换前台 {current.ForegroundChanges} 次") +
            $" · 最大延迟 {maxLate:0.##} {current.Timing.Unit}";
        void Report(bool batchFailed)
        {
            string finalMessage = batchFailed ? "注入被系统拒绝。" : message;
            string finalState = batchFailed ? "failed" : state;
            RunLog.Write("RunStop", $"{current.Name} · {finalState} · " +
                $"实际执行 {current.Root.Cursor.Completed} 次 · 总步数 {current.StepCount} · " +
                $"用时 {durationSeconds:0.0} 秒 · 最大延迟 {maxLate:0.##} {current.Timing.Unit} · {finalMessage}");
            Raise(() =>
            {
                StatusChanged?.Invoke(finalMessage);
                Completed?.Invoke(current.Id, finalState, finalMessage);
                Finished?.Invoke($"{summary} · {finalMessage}");
            });
        }

        if (activeBatch != null)
            pendingReports.Add((current.RunId, Report));
        else
            Report(false);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            StopAll();
        }

        // Joining outside the runtime lock lets the worker finish an in-flight wake.
        scheduler?.Dispose();
        broker.HoldExpired -= OnHoldExpired;
        broker.Dispose();
    }
}
