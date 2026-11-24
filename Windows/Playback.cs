using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class Playback : IDisposable
{
    private const int FocusTimeout = 500;
    private const int ReleaseTimeout = 3000;
    private const int StepInterval = 65;
    private readonly Timer timer = new() { Interval = 15 };
    private Run? run;

    internal Playback() => timer.Tick += (_, _) => Advance();

    internal event Action<string>? StatusChanged;
    internal bool IsRunning => run is not null;

    internal void Start(InputTarget target, IntPtr toolbox, Keys triggerKey,
        IReadOnlyList<MacroStep> steps, bool pinFocus)
    {
        if (IsRunning)
            return;

        if (steps.Count == 0)
        {
            StatusChanged?.Invoke("请先添加内容。");
            return;
        }

        var current = WindowsInput.TargetFromWindow(target.Window);
        if (target.Process == 0 || target.Process != current.Process ||
            target.Process == WindowsInput.GetCurrentProcessId() || WindowsInput.IsDesktopSwitcher(target.Window))
        {
            StatusChanged?.Invoke("请先点选目标窗口。");
            return;
        }

        bool restore = toolbox != IntPtr.Zero;
        IntPtr focus = restore ? IntPtr.Zero : WindowsInput.FocusedControl(target.Window, target.Process);
        if (restore && !WindowsInput.SetForegroundWindow(target.Window))
        {
            StatusChanged?.Invoke("未能切回目标。可切到目标窗口后按快捷键。");
            return;
        }

        run = new Run(target, toolbox, triggerKey, steps, pinFocus, focus);
        StatusChanged?.Invoke("正在发送 · 按住 Esc 停止");
        timer.Start();
    }

    private void Advance()
    {
        var current = run!;
        if (WindowsInput.IsDown(Keys.Escape))
        {
            Stop("已取消发送。");
            return;
        }

        long elapsed = current.Clock.ElapsedMilliseconds;
        var foreground = WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow());
        if (foreground.Window != current.Target.Window || foreground.Process != current.Target.Process)
        {
            if (current.Index == 0 && current.Offset == 0 &&
                foreground.Window == current.Toolbox && elapsed < FocusTimeout)
                return;

            Stop("目标窗口已切换，发送已停止。");
            return;
        }

        if (elapsed < current.ResumeAt)
            return;

        if (current.Index == current.Steps.Count)
        {
            Stop("已发送。");
            return;
        }

        if (WindowsInput.TypingKeysAreDown(current.TriggerKey))
        {
            if (current.Index == 0 && current.Offset == 0 && elapsed < ReleaseTimeout)
                return;
            Stop("检测到修饰键仍按住，发送已停止。");
            return;
        }

        var step = current.Steps[current.Index];
        if (step.Kind is ActionKind.Text or ActionKind.Keys)
        {
            IntPtr focus = WindowsInput.FocusedControl(foreground.Window, foreground.Process);
            if (current.PinFocus && current.Toolbox != IntPtr.Zero && current.Focus == IntPtr.Zero)
                current.Focus = focus;

            if (current.Offset == 0)
                current.StepFocus = focus;
            if (focus == IntPtr.Zero || (current.PinFocus && focus != current.Focus) ||
                focus != current.StepFocus)
            {
                if (focus == IntPtr.Zero && current.Index == 0 && elapsed < FocusTimeout)
                    return;
                Stop("目标输入焦点已失效，发送已停止。");
                return;
            }
        }

        var point = new Point(step.X, step.Y);
        if (step.Kind == ActionKind.Click && !WindowsInput.CanClick(current.Target, point))
        {
            Stop($"第 {current.Index + 1} 步的坐标不在目标窗口内，发送已停止。");
            return;
        }

        bool sent = step.Kind switch
        {
            ActionKind.Text => WindowsInput.SendBatch(current.Text, ref current.Offset),
            ActionKind.Keys => WindowsInput.SendKeys(step.Modifiers, step.Key),
            ActionKind.Click => WindowsInput.SendClick(point, step.Button),
            _ => true,
        };

        if (!sent)
        {
            Stop("Windows 未能发送全部内容。请检查目标窗口和权限。");
            return;
        }

        if (step.Kind == ActionKind.Text && current.Offset < current.Text.Length)
            return;

        current.Index++;
        current.Offset = 0;
        current.PrepareText();
        if (current.Index == current.Steps.Count && step.Kind != ActionKind.Wait)
        {
            Stop("已发送。");
            return;
        }
        current.ResumeAt = current.Clock.ElapsedMilliseconds +
            (step.Kind == ActionKind.Wait ? step.Milliseconds : StepInterval);
    }

    private void Stop(string message)
    {
        timer.Stop();
        run = null;
        StatusChanged?.Invoke(message);
    }

    public void Dispose()
    {
        timer.Dispose();
        run = null;
    }

    private sealed class Run(InputTarget target, IntPtr toolbox, Keys triggerKey,
        IReadOnlyList<MacroStep> steps, bool pinFocus, IntPtr focus)
    {
        internal readonly InputTarget Target = target;
        internal readonly IntPtr Toolbox = toolbox;
        internal readonly Keys TriggerKey = triggerKey;
        internal readonly IReadOnlyList<MacroStep> Steps = steps;
        internal readonly bool PinFocus = pinFocus;
        internal readonly Stopwatch Clock = Stopwatch.StartNew();
        internal IntPtr Focus = focus;
        internal IntPtr StepFocus;
        internal int Index;
        internal int Offset;
        internal long ResumeAt;
        internal string Text = At(steps, 0);

        internal void PrepareText() => Text = At(Steps, Index);

        private static string At(IReadOnlyList<MacroStep> steps, int index) =>
            index < steps.Count && steps[index].Kind == ActionKind.Text
                ? steps[index].Text.Replace("\r\n", "\r").Replace('\n', '\r') : "";
    }
}
