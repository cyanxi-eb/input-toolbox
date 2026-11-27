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

    internal Playback() => timer.Tick += (_, _) => Advance();

    internal event Action<string>? StatusChanged;
    internal event Action<string>? Finished;
    internal event Action<string, string>? Completed;
    internal event Action<Guid, int, string>? ProgressChanged;
    internal bool IsRunning => run is not null;

    internal string? Start(InputTarget target, IntPtr toolbox, Keys triggerKey, MacroRecipe macro, bool pinFocus)
    {
        if (IsRunning)
            return "已有一个桌面宏正在运行。";

        if (macro.Validate() is string validation)
            return Reject(validation);

        bool startsWithInput = NeedsInitialTarget(macro);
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

        run = new Run(macro, target, toolbox, triggerKey, pinFocus, focus, startsWithInput);
        StatusChanged?.Invoke($"正在运行 {macro.Name} · 按住 Esc 停止");
        timer.Start();
        return null;
    }

    internal static bool NeedsInitialTarget(MacroRecipe macro)
    {
        foreach (var step in macro.Steps)
        {
            if (step.Kind == ActionKind.Launch)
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
            if (step.Kind == ActionKind.Click && step.Coordinate == ClickCoordinate.Screen &&
                !WindowsInput.IsOnScreen(new Point(step.X, step.Y)))
                issues.Add($"屏幕坐标 ({step.X}, {step.Y}) 不在当前显示器范围内。");
        }
        return issues.Distinct(StringComparer.Ordinal).ToArray();
    }

    private string Reject(string message)
    {
        StatusChanged?.Invoke(message);
        return message;
    }

    private static bool NeedsInput(ActionKind kind) => kind is ActionKind.Text or ActionKind.Keys or ActionKind.Click;
    private static bool NeedsTarget(MacroStep step) => step.Kind is ActionKind.Text or ActionKind.Keys ||
        step.Kind == ActionKind.Click && step.Coordinate == ClickCoordinate.TargetWindow;

    private void Advance()
    {
        var current = run!;
        if (WindowsInput.IsDown(Keys.Escape))
        {
            Cancel();
            return;
        }

        long now = current.Host.ElapsedMilliseconds;
        current.Clock.Tick(now, current.Counter?.Poll(now));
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

        if (current.Locked && current.Launch is null && !CheckForeground(current, now))
            return;

        if (current.Launch is not null || current.Ai is not null)
        {
            CompletePending(current, now);
            return;
        }

        if (!current.Clock.Ready || current.Clock.Position < current.Clock.Due)
            return;

        if (current.WaitScheduled)
        {
            current.WaitScheduled = false;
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
        if (step.Kind is ActionKind.LoopStart or ActionKind.LoopEnd ||
            (NeedsInput(step.Kind) && now < current.SendAt))
            return;

        bool desktopClick = step.Kind == ActionKind.Click && step.Coordinate == ClickCoordinate.Screen &&
            !current.Locked;
        if (NeedsInput(step.Kind))
        {
            if (!current.Locked && step.Kind != ActionKind.Click)
            {
                var foreground = WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow());
                if (foreground.Window != IntPtr.Zero && foreground.Process != 0 &&
                    !WindowsInput.IsDesktopSwitcher(foreground.Window))
                {
                    current.Target = foreground;
                    current.Locked = true;
                }
            }
            if (!desktopClick && (!current.Locked || !CheckForeground(current, now)))
            {
                if (!current.Locked)
                    Stop("没有可接收输入的目标窗口。");
                return;
            }
            if (WindowsInput.TypingKeysAreDown(Keys.None))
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
                current.Clock.Wait(step.Duration);
                current.WaitScheduled = true;
                break;
            case ActionKind.Text:
            case ActionKind.Keys:
            case ActionKind.Click:
                if (!Send(current, step, now))
                    return;
                current.SendAt = now + current.StepInterval;
                break;
        }
        current.Cursor.Advance();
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
        if (step.Kind != ActionKind.Click)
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
            sent = WindowsInput.SendBatch(current.StepText, ref current.Offset);
            if (sent && current.Offset < current.StepText.Length)
                return false;
        }
        else if (step.Kind == ActionKind.Click)
        {
            var point = WindowsInput.ResolveClickPoint(current.Target, step);
            if (point is not Point resolved)
            {
                Stop("无法读取目标窗口位置，宏已停止。");
                return false;
            }
            if (step.Coordinate == ClickCoordinate.TargetWindow &&
                !WindowsInput.CanClick(current.Target, resolved))
            {
                Stop("点击位置不在目标窗口内，宏已停止。");
                return false;
            }
            sent = WindowsInput.SendClick(resolved, step.Button);
            if (sent && !current.Locked)
            {
                current.Target = WindowsInput.TargetFromPoint(resolved);
                current.Locked = current.Target.Window != IntPtr.Zero &&
                    !WindowsInput.IsDesktopSwitcher(current.Target.Window);
            }
        }
        else
        {
            sent = WindowsInput.SendKeys(step.Modifiers, step.Key);
        }
        if (!sent)
            Stop("Windows 只发送了部分输入或拒绝发送。请检查目标窗口和权限。");
        return sent;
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

    internal void Cancel()
    {
        if (IsRunning)
            Stop("已取消。", "cancelled");
    }

    private void Stop(string message, string state = "failed")
    {
        var current = run!;
        timer.Stop();
        run = null;
        current.Dispose();
        StatusChanged?.Invoke(message);
        Completed?.Invoke(state, message);
        Finished?.Invoke($"{current.Name} · 第 {Math.Min(current.Cursor.Index + 1, current.StepCount)} / {current.StepCount} 步" +
            $" · 已处理 {current.Cursor.Completed} 次 · {current.Host.Elapsed.TotalSeconds:0.0} 秒" +
            $" · 最大延迟 {current.MaxLate:0.##} {current.Timing.Unit} · {message}");
    }

    public void Dispose()
    {
        timer.Dispose();
        run?.Dispose();
        run = null;
    }

    private sealed class Run(MacroRecipe macro, InputTarget target, IntPtr toolbox, Keys triggerKey, bool pinFocus,
        IntPtr focus, bool locked) : IDisposable
    {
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
        internal int Offset;
        internal bool CursorMoved;
        internal long SendAt;
        internal bool WaitScheduled;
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
