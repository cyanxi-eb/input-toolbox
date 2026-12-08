using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class TriggerCaptureDialog : Form
{
    private readonly Label pad = Theme.Label("在这里按鼠标键或拨动滚轮", 12, bold: true);
    private readonly Label status = Theme.Label("直接按键盘单键或组合键，松开后完成录入。");
    private readonly Timer timer = new() { Interval = 15 };
    private readonly TriggerHooks hooks;
    private readonly TriggerRecording recording = new();
    private G502ButtonSession? g502;
    private bool hooksInstalled;

    internal TriggerCaptureDialog()
    {
        Text = "录入快捷键";
        Font = Theme.UiFont(9.5f);
        ClientSize = new Size(480, 200);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        BackColor = Theme.Surface;
        pad.AutoSize = false;
        pad.Dock = DockStyle.Fill;
        pad.TextAlign = ContentAlignment.MiddleCenter;
        pad.BackColor = Theme.AccentLight;
        pad.ForeColor = Theme.Accent;
        pad.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Current.CardHoverBorder) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
            e.Graphics.DrawRectangle(pen, 1, 1, pad.Width - 3, pad.Height - 3);
        };
        status.ForeColor = Theme.Muted;
        var cancel = Theme.Button("取消录入");
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        var bottom = Theme.Row(cancel);
        bottom.FlowDirection = FlowDirection.RightToLeft;
        Controls.Add(Theme.Stack(new Padding(16),
            (pad, SizeType.Percent, 100), (status, SizeType.AutoSize, 0), (bottom, SizeType.AutoSize, 0)));

        hooks = new TriggerHooks(() => false, (_, _) => { }, capture: ReadInput);
        Shown += (_, _) =>
        {
            hooksInstalled = hooks.Install();
            g502 = new G502ButtonSession(capture: true);
            timer.Start();
        };
        timer.Tick += (_, _) =>
        {
            g502?.Drain((input, _) => ReadInput(input, Cursor.Position));
            if (Result is not null)
                DialogResult = DialogResult.OK;
            else
                status.Text = recording.Feedback ?? (hooksInstalled ? "直接按键盘单键或组合键，松开后完成录入。"
                    : "Windows 未能开启键鼠录入，可返回手动选择。");
        };
    }

    internal TriggerBinding? Result => recording.Result;

    private bool ReadInput(TriggerHooks.TriggerEvent input, Point? point) => recording.Read(input,
        ActiveForm == this && (point is not { } position || pad.RectangleToScreen(pad.ClientRectangle).Contains(position)));

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            hooks.Dispose();
            g502?.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class TriggerRecording
{
    private readonly HashSet<(TriggerKind Kind, Keys Key, TriggerButton Button)> held = [];
    private TriggerBinding? candidate;
    private Keys firstModifier;
    private bool severalModifiers;
    private bool overlappingInputs;

    internal TriggerBinding? Result { get; private set; }
    internal string? Feedback { get; private set; }

    internal bool Read(TriggerHooks.TriggerEvent input, bool inside)
    {
        if (!input.Down && held.Remove(input.Binding))
        {
            if (held.Count == 0)
                Finish();
            return true;
        }
        if (!inside || Result.HasValue || (!input.Down && input.Key != Keys.PrintScreen))
            return false;
        if (input.Down && !input.IsPulse && !held.Add(input.Binding))
            return true;

        if (input.Kind == TriggerKind.MouseButton)
        {
            if (candidate is null && firstModifier == Keys.None)
                candidate = new TriggerBinding(Keys.None, button: input.Button);
            else if (!input.IsPulse || candidate?.Button != input.Button)
                overlappingInputs = true;
        }
        else if (MacroKeys.IsModifier(input.Key))
        {
            overlappingInputs |= candidate.HasValue;
            if (firstModifier == Keys.None)
                firstModifier = input.Key;
            else if (firstModifier != input.Key)
                severalModifiers = true;
        }
        else if (candidate is null)
        {
            Modifiers modifiers = 0;
            foreach (var key in held)
                if (key.Kind == TriggerKind.Key)
                    modifiers |= MacroKeys.ModifierOf(key.Key);
            candidate = new TriggerBinding(input.Key, modifiers);
        }
        else
            overlappingInputs = true;

        if (held.Count == 0)
            Finish();
        else
            Feedback = candidate is { } chosen ? $"{chosen} · 松开完成录入" : $"{Hotkey.KeyName(firstModifier)} · 可继续按键或直接松开";
        return true;
    }

    private void Finish()
    {
        var selected = candidate ?? (firstModifier != Keys.None && !severalModifiers
            ? new TriggerBinding(firstModifier) : (TriggerBinding?)null);
        if (overlappingInputs)
            Feedback = "请单独按键，或先按住修饰键再按一个键。";
        else if (selected is { IsEmergency: true })
            Feedback = "Ctrl + Alt + Q 用于急停，请录入其他键。";
        else if (selected is { IsValid: true } binding)
            Result = binding;
        else
            Feedback = "这次按键无法绑定，请重新录入一个单键或常用组合键。";
        candidate = null;
        firstModifier = Keys.None;
        severalModifiers = false;
        overlappingInputs = false;
    }
}
