using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace KeyboardTyper;

internal sealed class Playback : IDisposable
{
    private const int FocusTimeout = 800;
    private const int ReleaseTimeout = 3000;
    private readonly Timer timer = new() { Interval = 12 };
    private Run? run;

    private readonly InputBroker broker = new();
    private volatile string? inputFault;

    internal Playback()
    {
        broker.Fault += message => inputFault = message;
        timer.Tick += (_, _) => Advance();
    }

    internal event Action<string>? StatusChanged;
    internal event Action<string>? Finished;
    internal event Action<string, string>? Completed;
    internal event Action<Guid, int, string>? ProgressChanged;
    internal bool IsRunning => run is not null;

    internal string? Start(InputTarget target, IntPtr toolbox, Keys triggerKey, MacroRecipe macro, bool pinFocus, bool requireLock = false)
    {
        if (IsRunning)
            return "已有一个桌面宏正在运行。";

        if (macro.Validate() is string validation)
            return Reject(validation);

        if (!broker.ReleaseAll())
            return Reject(inputFault ?? "无法释放上次运行的按键。");
        inputFault = null;
        bool startsWithInput = NeedsInitialTarget(macro, requireLock);
        IntPtr focus = IntPtr.Zero;
        if (startsWithInput)
        {
            var current = WindowsInput.TargetFromWindow(target.Window);
            if (target.Process == 0 || target.Process != current.Process ||
                target.Process == WindowsInput.GetCurrentProcessId() || WindowsInput.IsDesktopSwitcher(target.Window))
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
                focus = WindowsInput.FocusedControl(target.Window, target.Process);
            }
        }

        run = new Run(macro, target, toolbox, triggerKey, pinFocus, focus, startsWithInput, requireLock || macro.LockTarget || pinFocus);
        StatusChanged?.Invoke($"正在运行 {macro.Name} · Ctrl+Alt+Q 急停或按住 Esc");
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

    private void Advance()
    {
        var current = run!;
        broker.Touch(current.Owner);
        broker.Touch(current.GestureOwner);
        if (inputFault is string fault)
        {
            Stop(fault);
            return;
        }
        if (WindowsInput.IsDown(Keys.Escape))
        {
            Cancel();
            return;
        }

        long now = current.Host.ElapsedMilliseconds;
        bool needsCounter = current.WaitingOnCounter || (!current.Cursor.Done && current.UsesCounterTime(current.Cursor.Current));
        current.Clock.Tick(now, current.Counter?.Poll(now), needsCounter);
        if (current.Clock.Error is string clockError)
        {
            Stop(clockError);
            return;
        }
        if (current.LastReportedStep != current.Cursor.Index || now >= current.NextReport)
        {
            current.LastReportedStep = current.Cursor.Index;
            current.NextReport = now + 250;
            string clock = current.Clock.Ready ? $"{current.Clock.Position:0.##} {current.Timing.Unit}" : "等待外部时钟";
            ProgressChanged?.Invoke(current.Id, current.Cursor.Index,
                $"第 {Math.Min(current.Cursor.Index + 1, current.StepCount)} / {current.StepCount} 步 · {clock}");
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
            Stop("已完成。", "succeeded");
            return;
        }

        var step = current.Cursor.Current;
        if (NeedsInput(step.Kind) && now < current.SendAt)
            return;
        if (!current.CursorMoved && WindowsInput.TypingKeysAreDown(current.TriggerKey))
        {
            if (now >= ReleaseTimeout)
                Stop("触发按键仍处于按下状态。");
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
            Stop("已完成。", "succeeded");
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
                    var active = WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow());
                    if (active.Window == current.Toolbox && !current.CursorMoved && now < FocusTimeout)
                        return;
                    if (active.Window == IntPtr.Zero || active.Process == 0 ||
                        active.Process == WindowsInput.GetCurrentProcessId() || WindowsInput.IsDesktopSwitcher(active.Window))
                    {
                        Stop("没有可接收输入的目标窗口。");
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
            if (broker.ForeignModifiersDown())
            {
                Stop("检测到修饰键按住，宏已停止。");
                return;
            }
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
            Stop("已完成。", "succeeded");
    }

    private bool CheckForeground(Run current, long now)
    {
        var active = WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow());
        if (active.Window == current.Target.Window && active.Process == current.Target.Process)
            return true;
        if (!current.CursorMoved && active.Window == current.Toolbox && now < FocusTimeout)
            return false;
        Stop("目标窗口已切换，宏已停止。");
        return false;
    }

    private bool Send(Run current, MacroStep step, long now)
    {
        if (!step.IsPointer)
        {
            IntPtr focus = WindowsInput.FocusedControl(current.Target.Window, current.Target.Process);
            if (current.PinFocus && current.Focus == IntPtr.Zero)
                current.Focus = focus;
            if (current.Offset == 0)
                current.StepFocus = focus;
            if (focus == IntPtr.Zero || focus != current.StepFocus || (current.PinFocus && focus != current.Focus))
            {
                if (focus == IntPtr.Zero && current.Cursor.Index == 0 && now < FocusTimeout)
                    return false;
                Stop("输入焦点不可用或已切换，宏已停止。");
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
                    Stop($"变量 {step.Variable} 尚无内容。");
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
            if (inputFault != null && run == current)
                Stop(inputFault);
            return sent;
        }
        if (!sent)
            Stop(inputFault ?? "Windows 拒绝发送文字。");
        return sent;
    }

    private bool SendGesture(Run current, MacroStep step, long now)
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
                return broker.MoveTo(point) && (broker.PressButton(owner, step.Button) || inputFault == null);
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
                Stop("无法执行此输入动作。");
                return false;
        }
    }

    private bool MovePointer(Run current, MacroStep step, Point point, long now)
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
        foreach (var key in WindowsInput.Chord(step.Modifiers, step.Key))
            if (broker.HoldsKey(key))
                return Hotkey.KeyName(key);
        return null;
    }

    private bool TapOrHold(Run current, MacroStep step, Point point)
    {
        if (current.PendingRelease)
        {
            if (!broker.ReleaseOwner(current.GestureOwner))
                return false;
            current.PendingRelease = false;
        }
        else if (HeldInput(step) is string held)
        {
            Stop($"第 {current.Cursor.Index + 1} 步不会生效：{held}已被本宏按住，请先添加松开动作。");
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
        else if (!(step.IsChord ? broker.TapKeys(step.Modifiers, step.Key) : broker.TapButton(point, step.Button)))
            return false;

        if (step.Kind == ActionKind.Click && !current.Locked)
        {
            current.Target = WindowsInput.TargetFromPoint(point);
            current.Locked = current.Target.Window != IntPtr.Zero && !WindowsInput.IsDesktopSwitcher(current.Target.Window);
        }
        if (++current.Iteration >= step.Repeat)
            return true;
        current.GestureDue = current.Position(step) + current.Delay(step, step.Interval);
        return false;
    }

    private bool TryPoint(Run current, MacroStep step, int x, int y, out Point point)
    {
        var resolved = WindowsInput.ResolvePoint(current.Target, step.Coordinate, x, y);
        point = resolved.GetValueOrDefault();
        if (resolved.HasValue)
            return ValidPoint(current, step, point);
        Stop("无法读取目标窗口位置，宏已停止。");
        return false;
    }

    private bool ValidPoint(Run current, MacroStep step, Point point)
    {
        if (step.Coordinate == ClickCoordinate.Screen ? WindowsInput.IsOnScreen(point) :
            WindowsInput.CanClick(current.Target, point))
            return true;
        Stop("鼠标位置超出所选坐标范围，宏已停止。");
        return false;
    }

    private void StartApplication(Run current, string executable, long now)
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
            Stop("无法打开应用。请检查文件和权限。");
        }
    }

    private void CompletePending(Run current, long now)
    {
        if (current.Ai is Task<string> ai)
        {
            if (!ai.IsCompleted)
            {
                if (now - current.PendingSince >= 90_000)
                    Stop("本机 AI 响应超时。");
                return;
            }
            if (ai.Status != TaskStatus.RanToCompletion)
            {
                // Observe the fault without exposing prompt or transport details in the log.
                _ = ai.Exception;
                Stop("本机 AI 请求失败。请检查 Ollama 和模型。");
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
                Stop("应用未在 10 秒内取得前台窗口。");
                return;
            }
            try
            {
                process.Refresh();
                if (process.HasExited)
                {
                    Stop("启动的进程在窗口就绪前已退出。");
                    return;
                }

                var foreground = WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow());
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
                Stop("无法确认启动的应用窗口。");
                return;
            }
        }
        current.Clock.Rebase();
        current.Cursor.Advance();
        current.SendAt = now + current.StepInterval;
        if (current.Cursor.Done)
            Stop("已完成。", "succeeded");
    }

    internal string EmergencyStop()
    {
        Cancel();
        return broker.ReleaseAll() ? "已急停。" : inputFault ?? "无法释放全部输入。";
    }

    internal void Cancel()
    {
        if (IsRunning)
            Stop("已取消。", "cancelled");
    }

    private void Stop(string message, string state = "failed")
    {
        var current = run!;
        bool released = broker.ReleaseOwner(current.GestureOwner) & broker.ReleaseOwner(current.Owner);
        if (!released || inputFault != null)
        {
            message = inputFault ?? "无法释放全部输入。";
            state = "failed";
        }
        timer.Stop();
        run = null;
        current.Dispose();
        StatusChanged?.Invoke(message);
        Completed?.Invoke(state, message);
        Finished?.Invoke($"{current.Name} · 第 {Math.Min(current.Cursor.Index + 1, current.StepCount)} / {current.StepCount} 步" +
            $" · 已处理 {current.Cursor.Completed} 次 · {current.Host.Elapsed.TotalSeconds:0.0} 秒" +
            (current.ForegroundChanges == 0 ? "" : $" · 切换前台 {current.ForegroundChanges} 次") +
            $" · 最大延迟 {current.MaxLate:0.##} {current.Timing.Unit} · {message}");
    }

    public void Dispose()
    {
        broker.Dispose();
        timer.Dispose();
        run?.Dispose();
        run = null;
    }

    private sealed class Run(MacroRecipe macro, InputTarget target, IntPtr toolbox, Keys triggerKey, bool pinFocus,
        IntPtr focus, bool locked, bool strict) : IDisposable
    {
        private bool UsesCounter(MacroStep step) => Timing.Kind == ClockKind.CounterFile && step.Unit == TimeUnit.Clock;
        internal bool UsesCounterTime(MacroStep step) => UsesCounter(step) &&
            (step.Duration > 0 || step.Hold > 0 || (step.Repeat > 1 && step.Interval > 0));

        internal double Position(MacroStep step) => UsesCounter(step) ? Clock.Position : Host.ElapsedMilliseconds;
        internal double Delay(MacroStep step, int value) => UsesCounter(step) ? value : Timing.ToMilliseconds(value, step.Unit);

        internal readonly Guid Owner = Guid.NewGuid();
        internal readonly Guid GestureOwner = Guid.NewGuid();
        internal readonly bool Strict = strict;
        internal bool PendingRelease;
        internal int Iteration, Segment;
        internal double GestureDue, MotionOrigin;
        internal long HostWaitUntil, NextMove;
        internal Point MotionStart;
        internal readonly string Name = macro.Name;
        internal readonly Guid Id = macro.Id;
        internal readonly int StepCount = macro.Steps.Count;
        internal readonly StepCursor Cursor = new(macro.Steps);
        internal readonly IntPtr Toolbox = toolbox;
        internal readonly Keys TriggerKey = triggerKey;
        internal readonly bool PinFocus = pinFocus;
        internal readonly Stopwatch Host = Stopwatch.StartNew();
        internal readonly ClockSettings Timing = macro.Timing ?? new();
        internal readonly int StepInterval = macro.Timing?.Kind switch
        {
            ClockKind.CounterFile => 12,
            ClockKind.Frames or ClockKind.Ticks => (int)Math.Max(5, Math.Min(65, Math.Round(1000 / macro.Timing.Rate))),
            _ => 65,
        };
        internal readonly MacroClock Clock = new(macro.Timing ?? new(), 0);
        internal readonly CounterFile? Counter = macro.Timing is { Kind: ClockKind.CounterFile } timing
            ? new CounterFile(timing.CounterPath!) : null;
        internal readonly CancellationTokenSource Cancel = new();
        internal readonly Dictionary<string, string> Variables = new(StringComparer.Ordinal);
        internal InputTarget Target = target;
        internal bool Locked = locked;
        internal IntPtr Focus = focus;
        internal IntPtr StepFocus;
        internal int ForegroundChanges;
        internal int Offset;
        internal bool CursorMoved;
        internal long SendAt;
        internal bool WaitScheduled, WaitingOnCounter;
        internal double MaxLate;
        internal long PendingSince;
        internal long NextReport;
        internal int LastReportedStep = -1;
        internal Process? Launch;
        internal IntPtr LaunchParent;
        internal bool LaunchActivationAttempted;
        internal Task<string>? Ai;
        internal string? StepText;

        public void Dispose()
        {
            Cancel.Cancel();
            Cancel.Dispose();
            Launch?.Dispose();
            if (Ai is Task<string> ai)
                _ = ai.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        }
    }
}
