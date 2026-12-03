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
using Timer = System.Windows.Forms.Timer;

namespace KeyboardTyper;

internal sealed class MacroRuntimeManager : IDisposable
{
    internal const int MaxConcurrentRuns = 8;
    private const int FocusTimeout = 800;
    private const int ReleaseTimeout = 3000;
    private readonly Timer timer = new() { Interval = 12 };
    private readonly List<MacroRun> runs = [];
    private readonly ConcurrentDictionary<Guid, string> watchedOwners = new();
    private readonly InputBroker broker;
    private readonly bool autoStart;
    private readonly Desktop desktop;
    private bool ticking, disposed;

    internal MacroRuntimeManager(InputBroker? broker = null, bool autoStart = true, Desktop? desktop = null)
    {
        this.broker = broker ?? new InputBroker();
        this.autoStart = autoStart;
        this.desktop = desktop ?? new Desktop();
        this.broker.HoldExpired += OnHoldExpired;
        timer.Tick += (_, _) => TickAll();
    }

    internal event Action<string>? StatusChanged;
    internal event Action<string>? Finished;
    internal event Action<Guid, string, string>? Completed;
    internal event Action<Guid, int, string>? ProgressChanged;
    internal int RunningCount => runs.Count;
    internal bool IsRunning => RunningCount != 0;
    internal IReadOnlyList<Guid> RunningMacroIds => runs.Select(run => run.Id).ToArray();

    private void OnHoldExpired(Guid owner, string message) => watchedOwners.TryUpdate(owner, message, "");

    // Keep target and keyboard state checks in the desktop runtime, with a substitute for deterministic scheduler tests.
    internal class Desktop
    {
        internal virtual InputTarget TargetFromWindow(IntPtr window) => WindowsInput.TargetFromWindow(window);
        internal virtual IntPtr ForegroundWindow() => WindowsInput.GetForegroundWindow();
        internal virtual IntPtr FocusedControl(InputTarget target) => WindowsInput.FocusedControl(target.Window, target.Process);
        internal virtual bool IsDesktopSwitcher(IntPtr window) => WindowsInput.IsDesktopSwitcher(window);
        internal virtual bool IsDown(Keys key) => WindowsInput.IsDown(key);
    }

    internal string? Start(InputTarget target, IntPtr toolbox, Keys triggerKey, MacroRecipe macro, bool pinFocus, bool requireLock = false)
    {
        if (disposed)
            return Reject("宏引擎已关闭。");
        if (macro.Validate() is string validation)
            return Reject(validation);
        if (RunningCount >= MaxConcurrentRuns)
            return Reject($"同时运行的宏已达上限（{MaxConcurrentRuns} 个），请先停止一个。");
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
            startsWithInput, requireLock || macro.LockTarget || pinFocus);
        watchedOwners.TryAdd(run.Owner, "");
        watchedOwners.TryAdd(run.GestureOwner, "");
        runs.Add(run);
        StatusChanged?.Invoke($"正在运行 {macro.Name} · Ctrl+Alt+Q 急停或按住 Esc");
        if (autoStart && IsRunning)
            timer.Start();
        return null;
    }

    internal static bool NeedsInitialTarget(MacroRecipe macro, bool requireBoundTarget = false)
    {
        foreach (var step in macro.Steps)
        {
            if (step.Kind == ActionKind.Launch || (!requireBoundTarget && step.Kind == ActionKind.Click && step.Coordinate == ClickCoordinate.Screen))
                return false;
            if (NeedsTarget(step))
                return true;
        }
        return false;
    }

    internal static IReadOnlyList<string> Diagnose(MacroRecipe macro, InputTarget target)
    {
        var issues = new List<string>();
        if (macro.Validate() is string validation)
            issues.Add(validation);
        if (NeedsInitialTarget(macro) && (target.Window == IntPtr.Zero || target.Process == 0))
            issues.Add("这个宏需要目标窗口，请先绑定或点选目标。");
        var variables = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in macro.Steps)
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
        StatusChanged?.Invoke(message);
        return message;
    }

    private static bool NeedsInput(ActionKind kind) => kind is ActionKind.Text or ActionKind.Keys
        or ActionKind.KeyDown or ActionKind.KeyUp or ActionKind.Click or ActionKind.Move or ActionKind.MouseDown
        or ActionKind.MouseUp or ActionKind.Wheel or ActionKind.Drag;
    private static bool NeedsTarget(MacroStep step) => step.IsChord || step.Kind == ActionKind.Text ||
        step.IsPointer && step.Coordinate == ClickCoordinate.TargetWindow;

    internal void TickAll()
    {
        if (ticking || disposed)
            return;
        ticking = true;
        try
        {
            if (desktop.IsDown(Keys.Escape))
            {
                StopAll();
                return;
            }

            foreach (var run in runs.ToArray())
            {
                if (!runs.Contains(run))
                    continue;
                try
                {
                    Advance(run);
                }
                catch (Exception)
                {
                    Stop(run, broker.TakeFault() ?? "宏内部错误。");
                }
            }
        }
        finally
        {
            ticking = false;
        }
    }

    private void Advance(MacroRun current)
    {
        broker.Touch(current.Owner);
        broker.Touch(current.GestureOwner);
        string fault = watchedOwners[current.Owner];
        if (fault.Length == 0)
            fault = watchedOwners[current.GestureOwner];
        if (fault.Length != 0)
        {
            Stop(current, fault);
            return;
        }

        long now = current.Host.ElapsedMilliseconds;
        bool needsCounter = current.WaitingOnCounter || (!current.Cursor.Done && current.UsesCounterTime(current.Cursor.Current));
        current.Clock.Tick(now, current.Counter?.Poll(now), needsCounter);
        if (current.Clock.Error is string clockError)
        {
            Stop(current, clockError);
            return;
        }
        if (current.LastReportedStep != current.Cursor.Index || now >= current.NextReport)
        {
            current.LastReportedStep = current.Cursor.Index;
            current.NextReport = now + 250;
            string clock = current.Clock.Ready ? $"{current.Clock.Position:0.##} {current.Timing.Unit}" : "等待外部时钟";
            ProgressChanged?.Invoke(current.Id, current.Cursor.Index,
                $"第 {Math.Min(current.Cursor.Index + 1, current.StepCount)} / {current.StepCount} 步 · {clock}");
            if (!runs.Contains(current))
                return;
        }

        if (current.Strict && current.Locked && current.Launch is null && !CheckForeground(current, now))
            return;

        if (current.Launch is not null || current.Ai is not null)
        {
            CompletePending(current, now);
            return;
        }

        if ((needsCounter && !current.Clock.Ready) || current.Clock.Position < current.Clock.Due || now < current.HostWaitUntil)
            return;

        if (current.WaitScheduled)
        {
            current.WaitScheduled = false;
            current.WaitingOnCounter = false;
            current.MaxLate = Math.Max(current.MaxLate, current.Clock.LateBy);
            if (current.Timing.Kind != ClockKind.CounterFile &&
                current.Clock.LateBy * 1000 / current.Timing.PerSecond > 250)
                current.Clock.Rebase();
        }

        if (current.Cursor.Done)
        {
            Stop(current, "已完成。", "succeeded");
            return;
        }

        var step = current.Cursor.Current;
        if (NeedsInput(step.Kind) && now < current.SendAt)
            return;
        if (!current.CursorMoved && (broker.ForeignModifiersDown(desktop.IsDown) ||
            (current.TriggerKey != Keys.None && desktop.IsDown(current.TriggerKey))))
        {
            if (now >= ReleaseTimeout)
                Stop(current, "触发按键仍处于按下状态。");
            return;
        }
        for (int i = 0; i < 32 && !current.Cursor.Done &&
            current.Cursor.Current.Kind is ActionKind.LoopStart or ActionKind.LoopEnd; i++)
        {
            current.CursorMoved = true;
            current.Cursor.Advance();
        }
        if (current.Cursor.Done)
        {
            Stop(current, "已完成。", "succeeded");
            return;
        }
        step = current.Cursor.Current;
        if ((current.UsesCounterTime(step) && !current.Clock.Ready) ||
            step.Kind is ActionKind.LoopStart or ActionKind.LoopEnd ||
            (NeedsInput(step.Kind) && now < current.SendAt))
            return;

        if (NeedsInput(step.Kind))
        {
            if (NeedsTarget(step))
            {
                if (!current.Locked || (!current.Strict && !step.IsPointer))
                {
                    var active = desktop.TargetFromWindow(desktop.ForegroundWindow());
                    if (active.Window == current.Toolbox && !current.CursorMoved && now < FocusTimeout)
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
                if (current.Strict && !CheckForeground(current, now))
                    return;
            }
            bool releasing = current.PendingRelease || step.Kind is ActionKind.KeyUp or ActionKind.MouseUp;
            if (!releasing && broker.ForeignModifiersDown(desktop.IsDown))
            {
                // Give the user time to release a shortcut that may be starting another macro.
                current.ModifiersBlockedSince ??= now;
                if (now - current.ModifiersBlockedSince.Value >= ReleaseTimeout)
                    Stop(current, "检测到修饰键按住，宏已停止。");
                return;
            }
            current.ModifiersBlockedSince = null;
        }

        current.CursorMoved = true;
        switch (step.Kind)
        {
            case ActionKind.Launch:
                StartApplication(current, step.Executable!, now);
                return;
            case ActionKind.Ai:
                current.Ai = OllamaClient.Generate(step.Model!, step.Prompt!, current.Cancel.Token);
                current.PendingSince = now;
                return;
            case ActionKind.Wait:
                if (step.Unit == TimeUnit.Milliseconds && current.Timing.Kind == ClockKind.CounterFile)
                    current.HostWaitUntil = now + step.Duration;
                else
                    current.Clock.Wait(step.Unit == TimeUnit.Clock ? step.Duration :
                        step.Duration * current.Timing.PerSecond / 1000.0);
                current.WaitingOnCounter = current.UsesCounterTime(step);
                current.WaitScheduled = true;
                break;
            case var input when NeedsInput(input):
                if (!Send(current, step, now))
                    return;
                current.SendAt = now + current.StepInterval;
                break;
        }
        current.Cursor.Advance();
        current.GestureDue = 0;
        current.Segment = current.Iteration = 0;
        current.Offset = 0;
        current.StepText = null;
        if (current.Cursor.Done && !current.WaitScheduled)
            Stop(current, "已完成。", "succeeded");
    }

    private bool CheckForeground(MacroRun current, long now)
    {
        var active = desktop.TargetFromWindow(desktop.ForegroundWindow());
        if (active.Window == current.Target.Window && active.Process == current.Target.Process)
            return true;
        if (!current.CursorMoved && active.Window == current.Toolbox && now < FocusTimeout)
            return false;
        Stop(current, "目标窗口已切换，宏已停止。");
        return false;
    }

    private bool Send(MacroRun current, MacroStep step, long now)
    {
        if (!step.IsPointer)
        {
            IntPtr focus = desktop.FocusedControl(current.Target);
            if (current.PinFocus && current.Focus == IntPtr.Zero)
                current.Focus = focus;
            if (current.Offset == 0)
                current.StepFocus = focus;
            if (focus == IntPtr.Zero || focus != current.StepFocus || (current.PinFocus && focus != current.Focus))
            {
                if (focus == IntPtr.Zero && current.Cursor.Index == 0 && now < FocusTimeout)
                    return false;
                Stop(current, "输入焦点不可用或已切换，宏已停止。");
                return false;
            }
        }

        bool sent;
        if (step.Kind == ActionKind.Text)
        {
            if (current.StepText is null)
            {
                string? text = step.Text;
                if (!string.IsNullOrEmpty(step.Variable) && !current.Variables.TryGetValue(step.Variable!, out text))
                {
                    Stop(current, $"变量 {step.Variable} 尚无内容。");
                    return false;
                }
                current.StepText = text!.Replace("\r\n", "\r").Replace('\n', '\r');
            }
            sent = broker.Text(current.StepText, ref current.Offset);
            if (sent && current.Offset < current.StepText.Length)
                return false;
        }
        else
        {
            sent = SendGesture(current, step, now);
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

    private bool SendGesture(MacroRun current, MacroStep step, long now)
    {
        if (current.Position(step) < current.GestureDue)
            return false;
        Point point = default;
        if (step.IsPointer && !TryPoint(current, step, step.X, step.Y, out point))
            return false;

        var owner = current.Owner;
        switch (step.Kind)
        {
            case ActionKind.KeyDown:
            case ActionKind.KeyUp:
                return broker.SetChord(owner, step.Modifiers, step.Key, step.Kind == ActionKind.KeyDown);
            case ActionKind.MouseDown:
                return broker.MoveTo(point) && (broker.PressButton(owner, step.Button) || broker.HoldsButton(step.Button));
            case ActionKind.MouseUp:
                return broker.MoveTo(point) && broker.ReleaseButton(owner, step.Button);
            case ActionKind.Wheel:
                return broker.MoveTo(point) && broker.Wheel(step.Delta);
            case ActionKind.Drag:
            case ActionKind.Move:
                return MovePointer(current, step, point, now);
            case ActionKind.Keys:
            case ActionKind.Click:
                return TapOrHold(current, step, point);
            default:
                Stop(current, "无法执行此输入动作。");
                return false;
        }
    }

    private bool MovePointer(MacroRun current, MacroStep step, Point point, long now)
    {
        if (step.Kind == ActionKind.Move && step.Duration == 0)
            return broker.MoveTo(point);
        if (current.Segment == 0)
        {
            current.MotionStart = Cursor.Position;
            if (step.Kind == ActionKind.Drag &&
                (!TryPoint(current, step, step.FromX, step.FromY, out current.MotionStart) ||
                !broker.MoveTo(current.MotionStart) || !broker.PressButton(current.GestureOwner, ClickButton.Left)))
                return false;
            current.MotionOrigin = current.Position(step);
        }
        else
        {
            if (now < current.NextMove)
                return false;
            var from = current.MotionStart;
            double fraction = current.Segment / 10.0;
            var next = new Point((int)Math.Round(from.X + (point.X - (double)from.X) * fraction),
                (int)Math.Round(from.Y + (point.Y - (double)from.Y) * fraction));
            if (!ValidPoint(current, step, next) || !broker.MoveTo(next))
                return false;
            if (current.Segment == 10)
                return step.Kind == ActionKind.Move || broker.ReleaseButton(current.GestureOwner, ClickButton.Left);
        }
        current.Segment++;
        current.NextMove = now + 8;
        current.GestureDue = current.MotionOrigin + current.Delay(step, step.Duration) * current.Segment / 10;
        return false;
    }

    private string? HeldInput(MacroStep step)
    {
        if (step.Kind == ActionKind.Click)
            return broker.HoldsButton(step.Button) ? MacroStep.ButtonName(step.Button) : null;
        return broker.HoldsKey(step.Key) ? Hotkey.KeyName(step.Key) : null;
    }

    private bool TapOrHold(MacroRun current, MacroStep step, Point point)
    {
        if (current.PendingRelease)
        {
            if (!broker.ReleaseOwner(current.GestureOwner))
                return false;
            current.PendingRelease = false;
        }
        else if (HeldInput(step) is string held)
        {
            Stop(current, $"第 {current.Cursor.Index + 1} 步不会生效：{held}已被宏按住，请先添加松开动作。");
            return false;
        }
        else if (step.Hold > 0)
        {
            bool pressed = step.IsChord ? broker.SetChord(current.GestureOwner, step.Modifiers, step.Key, true) :
                broker.MoveTo(point) && broker.PressButton(current.GestureOwner, step.Button);
            if (pressed)
            {
                current.PendingRelease = true;
                current.GestureDue = current.Position(step) + current.Delay(step, step.Hold);
            }
            return false;
        }
        else if (!(step.IsChord ? broker.TapKeys(current.GestureOwner, step.Modifiers, step.Key) : broker.TapButton(point, step.Button)))
            return false;

        if (step.Kind == ActionKind.Click && !current.Locked)
        {
            current.Target = WindowsInput.TargetFromPoint(point);
            current.Locked = current.Target.Window != IntPtr.Zero && !desktop.IsDesktopSwitcher(current.Target.Window);
        }
        if (++current.Iteration >= step.Repeat)
            return true;
        current.GestureDue = current.Position(step) + current.Delay(step, step.Interval);
        return false;
    }

    private bool TryPoint(MacroRun current, MacroStep step, int x, int y, out Point point)
    {
        var resolved = WindowsInput.ResolvePoint(current.Target, step.Coordinate, x, y);
        point = resolved.GetValueOrDefault();
        if (resolved.HasValue)
            return ValidPoint(current, step, point);
        Stop(current, "无法读取目标窗口位置，宏已停止。");
        return false;
    }

    private bool ValidPoint(MacroRun current, MacroStep step, Point point)
    {
        if (step.Coordinate == ClickCoordinate.Screen ? WindowsInput.IsOnScreen(point) :
            WindowsInput.CanClick(current.Target, point))
            return true;
        Stop(current, "鼠标位置超出所选坐标范围，宏已停止。");
        return false;
    }

    private void StartApplication(MacroRun current, string executable, long now)
    {
        try
        {
            current.LaunchParent = WindowsInput.GetForegroundWindow();
            current.LaunchActivationAttempted = false;
            current.Launch = Process.Start(new ProcessStartInfo(executable)
            {
                WorkingDirectory = Path.GetDirectoryName(executable),
                UseShellExecute = false,
            }) ?? throw new InvalidOperationException();
            current.PendingSince = now;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException
            or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            Stop(current, "无法打开应用。请检查文件和权限。");
        }
    }

    private void CompletePending(MacroRun current, long now)
    {
        if (current.Ai is Task<string> ai)
        {
            if (!ai.IsCompleted)
            {
                if (now - current.PendingSince >= 90_000)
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
            current.Variables[current.Cursor.Current.Variable!] = ai.Result;
            current.Ai = null;
        }
        else
        {
            var process = current.Launch!;
            if (now - current.PendingSince >= 10000)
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
                    if (!current.LaunchActivationAttempted && foreground.Window == current.LaunchParent &&
                        candidate != IntPtr.Zero)
                    {
                        current.LaunchActivationAttempted = true;
                        WindowsInput.SetForegroundWindow(candidate);
                    }
                    return;
                }
                current.Target = foreground;
                current.Locked = true;
                process.Dispose();
                current.Launch = null;
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException)
            {
                Stop(current, "无法确认启动的应用窗口。");
                return;
            }
        }
        current.Clock.Rebase();
        current.Cursor.Advance();
        current.SendAt = now + current.StepInterval;
        if (current.Cursor.Done)
            Stop(current, "已完成。", "succeeded");
    }

    internal bool StopRun(Guid macroId)
    {
        var current = runs.Find(run => run.Id == macroId);
        if (current == null)
            return false;
        Stop(current, "已取消。", "cancelled");
        return true;
    }

    internal void StopAll()
    {
        foreach (var run in runs.ToArray())
            Stop(run, "已取消。", "cancelled");
    }

    internal string EmergencyStop()
    {
        StopAll();
        bool released = broker.ReleaseAll();
        string? fault = broker.TakeFault();
        return released ? "已急停。" : fault ?? "无法释放全部输入。";
    }

    internal void Cancel() => StopAll();

    private void Stop(MacroRun current, string message, string state = "failed")
    {
        if (!runs.Remove(current))
            return;
        watchedOwners.TryRemove(current.Owner, out _);
        watchedOwners.TryRemove(current.GestureOwner, out _);
        if (!IsRunning)
            timer.Stop();
        bool released = broker.ReleaseOwner(current.GestureOwner) & broker.ReleaseOwner(current.Owner);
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
        StatusChanged?.Invoke(message);
        Completed?.Invoke(current.Id, state, message);
        Finished?.Invoke($"{current.Name} · 第 {Math.Min(current.Cursor.Index + 1, current.StepCount)} / {current.StepCount} 步" +
            $" · 已处理 {current.Cursor.Completed} 次 · {current.Host.Elapsed.TotalSeconds:0.0} 秒" +
            (current.ForegroundChanges == 0 ? "" : $" · 切换前台 {current.ForegroundChanges} 次") +
            $" · 最大延迟 {current.MaxLate:0.##} {current.Timing.Unit} · {message}");
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        timer.Stop();
        try
        {
            StopAll();
        }
        finally
        {
            broker.HoldExpired -= OnHoldExpired;
            broker.Dispose();
            timer.Dispose();
        }
    }
}
