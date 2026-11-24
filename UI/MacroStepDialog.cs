using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class MacroStepDialog : Form
{
    private readonly ComboBox kind = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 170, AccessibleName = "动作类型",
    };
    private readonly TextBox text = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical,
        MaxLength = int.MaxValue, AccessibleName = "宏文字",
    };
    private readonly ChordPicker keys = new(MacroStep.PlaybackKeys);
    private readonly ComboBox clickButton = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 82, AccessibleName = "鼠标按钮",
    };
    private readonly NumericUpDown x = Coordinate("X 坐标");
    private readonly NumericUpDown y = Coordinate("Y 坐标");
    private readonly NumericUpDown wait = new()
    {
        Minimum = 50, Maximum = 60000, Increment = 50, Value = 250,
        Width = 110, AccessibleName = "等待毫秒",
    };
    private readonly Label hint = Theme.Label("");
    private readonly Panel editor = new() { Dock = DockStyle.Fill };
    private readonly Button capture = Theme.Button("3 秒后取坐标");
    private readonly Button accept = Theme.Button("确定", primary: true);
    private readonly Panel clickOptions = new() { Dock = DockStyle.Fill };
    private readonly Panel delayOptions = new() { Dock = DockStyle.Fill };
    private readonly Timer captureTimer = new() { Interval = 100 };
    private readonly Stopwatch captureClock = new();

    internal MacroStepDialog(MacroStep? original)
    {
        Text = original is null ? "添加动作" : "编辑动作";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(480, 257);
        BackColor = Color.White;
        Font = new Font("Segoe UI", 10F);

        var cancel = Theme.Button("取消");
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        var buttons = Theme.Row(accept, cancel);
        buttons.FlowDirection = FlowDirection.RightToLeft;
        buttons.Controls.SetChildIndex(cancel, 0);
        Controls.Add(Theme.Stack(new Padding(18),
            (kind, SizeType.AutoSize, 0),
            (hint, SizeType.Absolute, 34),
            (editor, SizeType.Percent, 100),
            (buttons, SizeType.AutoSize, 0)));

        hint.ForeColor = Theme.Muted;
        hint.Margin = new Padding(0, 6, 0, 0);
        editor.Padding = new Padding(0, 0, 0, 12);
        clickOptions.Controls.Add(Theme.Stack(Padding.Empty,
            (Theme.Row(clickButton, Theme.Label("X"), x, Theme.Label("Y"), y), SizeType.AutoSize, 0),
            (Theme.Row(capture), SizeType.AutoSize, 0)));
        delayOptions.Controls.Add(Theme.Row(wait, Theme.Label("ms")));
        kind.Items.AddRange(Enum.GetValues(typeof(ActionKind)).Cast<ActionKind>()
            .Select(value => (object)new MacroStep { Kind = value }.TypeName).ToArray());
        clickButton.Items.AddRange(Enum.GetValues(typeof(ClickButton)).Cast<ClickButton>()
            .Select(value => (object)MacroStep.ButtonName(value)).ToArray());

        clickButton.SelectedIndex = (int)(original?.Button ?? ClickButton.Left);
        kind.SelectedIndexChanged += (_, _) => ShowEditor();
        capture.Click += (_, _) => StartCapture();
        captureTimer.Tick += (_, _) => CapturePosition();
        accept.Click += (_, _) => ConfirmStep();
        if (original is not null)
        {
            text.Text = original.Text;
            if (original.Kind == ActionKind.Keys)
                keys.Value = new Hotkey(original.Modifiers, original.Key);
            x.Value = original.X;
            y.Value = original.Y;
            if (original.Kind == ActionKind.Wait)
                wait.Value = original.Milliseconds;
        }
        kind.SelectedIndex = (int)(original?.Kind ?? ActionKind.Text);
        ActiveControl = kind;
    }

    internal MacroStep? Result { get; private set; }

    private static NumericUpDown Coordinate(string label) => new()
    {
        Minimum = int.MinValue, Maximum = int.MaxValue,
        Width = 96, AccessibleName = label,
    };

    private void ShowEditor()
    {
        editor.Controls.Clear();
        ActionKind selected = (ActionKind)kind.SelectedIndex;
        hint.Text = selected switch
        {
            ActionKind.Text => "保存宏时，文字会随宏一起加密保存在本机。",
            ActionKind.Keys => "选择主键。Ctrl、Alt、Shift 和 Win 可选。",
            ActionKind.Click => "输入屏幕坐标，或取点后把鼠标移到目标位置。",
            _ => "设置等待时间（50–60000 毫秒）。",
        };
        Control content = selected switch
        {
            ActionKind.Text => text,
            ActionKind.Keys => keys,
            ActionKind.Click => clickOptions,
            _ => delayOptions,
        };
        editor.Controls.Add(content);
        AcceptButton = selected == ActionKind.Text ? null : accept;
    }

    private void StartCapture()
    {
        captureClock.Restart();
        capture.Enabled = false;
        kind.Enabled = false;
        accept.Enabled = false;
        hint.Text = "请把鼠标移到目标位置，3 秒后取点。按住 Esc 取消。";
        captureTimer.Start();
    }

    private void CapturePosition()
    {
        bool canceled = WindowsInput.IsDown(Keys.Escape);
        if (!canceled && captureClock.ElapsedMilliseconds < 3000)
            return;

        captureTimer.Stop();
        kind.Enabled = true;
        accept.Enabled = true;
        capture.Enabled = true;
        if (canceled)
        {
            hint.Text = "已取消取点。";
            return;
        }

        Point point = Cursor.Position;
        x.Value = point.X;
        y.Value = point.Y;
        hint.Text = $"已取点 ({point.X}, {point.Y})。";
    }

    private void ConfirmStep()
    {
        var chord = keys.Value;
        var step = (ActionKind)kind.SelectedIndex switch
        {
            ActionKind.Text => new MacroStep { Kind = ActionKind.Text, Text = text.Text },
            ActionKind.Keys => new MacroStep { Kind = ActionKind.Keys, Key = chord.Key, Modifiers = chord.Modifiers },
            ActionKind.Click => new MacroStep
            {
                Kind = ActionKind.Click, Button = (ClickButton)clickButton.SelectedIndex, X = (int)x.Value, Y = (int)y.Value,
            },
            _ => new MacroStep { Kind = ActionKind.Wait, Milliseconds = (int)wait.Value },
        };
        if (!step.IsValid())
        {
            hint.Text = "请填写此动作的内容。";
            return;
        }
        Result = step;
        DialogResult = DialogResult.OK;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            captureTimer.Dispose();
            text.Dispose();
            keys.Dispose();
            clickOptions.Dispose();
            delayOptions.Dispose();
        }
        base.Dispose(disposing);
    }
}
