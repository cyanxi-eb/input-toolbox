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
    private readonly ComboBox coordinate = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 130, AccessibleName = "坐标基准",
    };
    private readonly NumericUpDown x = Coordinate("X 坐标");
    private readonly NumericUpDown y = Coordinate("Y 坐标");
    private readonly NumericUpDown wait = new()
    {
        Minimum = 1, Maximum = 86_400_000, Value = 250,
        Width = 120, AccessibleName = "等待量",
    };
    private readonly NumericUpDown count = new() { Minimum = 2, Maximum = 100000, Value = 3, AccessibleName = "循环次数" };
    private readonly CheckBox useVariable = new() { Text = "引用变量", AutoSize = true };
    private readonly TextBox textVariable = new() { Width = 195, AccessibleName = "文字来源变量" };
    private readonly TextBox executable = new() { Width = 330, AccessibleName = "应用路径" };
    private readonly TextBox model = new() { Width = 160, AccessibleName = "Ollama 模型" };
    private readonly TextBox aiVariable = new() { Width = 115, Text = "answer", AccessibleName = "AI 输出变量" };
    private readonly TextBox prompt = new() { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical,
        AccessibleName = "AI 提示", MaxLength = 16000 };
    private readonly Label hint = Theme.Label("");
    private readonly Panel editor = new() { Dock = DockStyle.Fill };
    private readonly Button capture = Theme.Button("3 秒后取坐标");
    private readonly Button captureKeys = Theme.Button("按键录入");
    private readonly Button accept = Theme.Button("确定", primary: true);
    private readonly Panel clickOptions = new() { Dock = DockStyle.Fill };
    private readonly Panel delayOptions = new() { Dock = DockStyle.Fill };
    private readonly Control[] options;
    private readonly Timer captureTimer = new() { Interval = 100 };
    private readonly Stopwatch captureClock = new();
    private readonly string unit;
    private bool waitingForKeys;

    internal MacroStepDialog(MacroStep? original, ActionKind initial, string unit)
    {
        this.unit = unit;
        Text = original is null ? "添加动作" : "编辑动作";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(520, 330);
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
            (Theme.Row(clickButton, coordinate, Theme.Label("X"), x, Theme.Label("Y"), y), SizeType.AutoSize, 0),
            (Theme.Row(capture), SizeType.AutoSize, 0)));
        delayOptions.Controls.Add(Theme.Row(wait, Theme.Label(unit)));
        var variableOptions = Theme.Row(useVariable, textVariable);
        var textOptions = Theme.Stack(Padding.Empty, (variableOptions, SizeType.AutoSize, 0), (text, SizeType.Percent, 100));
        useVariable.CheckedChanged += (_, _) =>
        {
            text.Enabled = !useVariable.Checked;
            textVariable.Enabled = useVariable.Checked;
        };
        textVariable.Enabled = false;
        var browse = Theme.Button("选择 EXE");
        browse.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "Windows 应用 (*.exe)|*.exe", CheckFileExists = true };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                executable.Text = dialog.FileName;
        };
        var aiOptions = Theme.Stack(Padding.Empty,
            (Theme.Row(Theme.Label("模型"), model, Theme.Label("变量"), aiVariable), SizeType.AutoSize, 0),
            (prompt, SizeType.Percent, 100));
        var keyOptions = Theme.Stack(Padding.Empty,
            (Theme.Row(captureKeys), SizeType.AutoSize, 0), (keys, SizeType.AutoSize, 0));
        options = [textOptions, keyOptions, clickOptions, delayOptions, Theme.Row(executable, browse),
            Theme.Row(count, Theme.Label("次")), Theme.Label("返回最近的循环开始。"), aiOptions];
        kind.Items.AddRange(Enum.GetValues(typeof(ActionKind)).Cast<ActionKind>()
            .Select(value => (object)new MacroStep { Kind = value }.TypeName).ToArray());
        clickButton.Items.AddRange(Enum.GetValues(typeof(ClickButton)).Cast<ClickButton>()
            .Select(value => (object)MacroStep.ButtonName(value)).ToArray());
        coordinate.Items.AddRange(Enum.GetValues(typeof(ClickCoordinate)).Cast<ClickCoordinate>()
            .Select(value => (object)(value == ClickCoordinate.TargetWindow ? "目标窗口" : "屏幕")).ToArray());

        clickButton.SelectedIndex = (int)(original?.Button ?? ClickButton.Left);
        coordinate.SelectedIndex = (int)(original?.Coordinate ?? ClickCoordinate.Screen);
        kind.SelectedIndexChanged += (_, _) => ShowEditor();
        capture.Click += (_, _) => StartCapture();
        captureKeys.Click += (_, _) =>
        {
            SetKeyCapture(!waitingForKeys);
            if (waitingForKeys)
                captureKeys.Focus();
        };
        captureTimer.Tick += (_, _) => CapturePosition();
        accept.Click += (_, _) => ConfirmStep();
        if (original is not null)
        {
            text.Text = original.Text ?? "";
            textVariable.Text = original.Variable ?? "";
            aiVariable.Text = original.Variable ?? "answer";
            useVariable.Checked = original.Kind == ActionKind.Text && !string.IsNullOrEmpty(original.Variable);
            executable.Text = original.Executable ?? "";
            prompt.Text = original.Prompt ?? "";
            model.Text = original.Model ?? "";
            if (original.Kind == ActionKind.Keys)
                keys.Value = new Hotkey(original.Modifiers, original.Key);
            x.Value = original.X;
            y.Value = original.Y;
            if (original.Kind == ActionKind.Wait)
                wait.Value = original.Duration;
            if (original.Kind == ActionKind.LoopStart)
                count.Value = original.Repetitions;
        }
        else
        {
            wait.Value = unit == "ms" ? 250 : 1;
        }
        kind.SelectedIndex = (int)(original?.Kind ?? initial);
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
        SetKeyCapture(false);
        editor.Controls.Clear();
        ActionKind selected = (ActionKind)kind.SelectedIndex;
        hint.Text = selected switch
        {
            ActionKind.Text => "输入固定文字，或引用此前 AI 动作产生的变量。",
            ActionKind.Keys => "可直接按下组合键，也能手动选择。",
            ActionKind.Click => coordinate.SelectedIndex == (int)ClickCoordinate.TargetWindow
                ? "坐标相对目标窗口左上角，适合窗口移动或分辨率变化。"
                : "输入屏幕坐标，或取点后把鼠标移到目标位置。",
            ActionKind.Wait => $"设置等待量，当前时钟单位为 {unit}。",
            ActionKind.Launch => "选择本地 EXE。后续输入会使用该进程的前台窗口。",
            ActionKind.LoopStart => "设置重复次数，并在循环末尾放置「循环结束」。",
            ActionKind.LoopEnd => "配对后回到循环开始，直到达到设置的次数。",
            _ => "本机 Ollama 生成文字，结果写入本次运行的变量。",
        };
        editor.Controls.Add(options[kind.SelectedIndex]);
        AcceptButton = selected is ActionKind.Text or ActionKind.Ai ? null : accept;
    }

    private void SetKeyCapture(bool listening)
    {
        waitingForKeys = listening;
        captureKeys.Text = listening ? "取消录入" : "按键录入";
        if (listening)
            hint.Text = "请按下要录入的组合键，Esc 取消。";
        else if (kind.SelectedIndex == (int)ActionKind.Keys)
            hint.Text = "可直接按下组合键，也能手动选择。";
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!waitingForKeys)
            return base.ProcessCmdKey(ref msg, keyData);

        var key = keyData & Keys.KeyCode;
        if (key == Keys.Escape)
        {
            SetKeyCapture(false);
            return true;
        }

        if (key is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin)
            return true;
        if (!MacroStep.PlaybackKeys.Contains(key))
        {
            hint.Text = "这个键暂不支持，可换一个键或按 Esc 退出录入。";
            return true;
        }

        Modifiers modifiers = 0;
        if ((keyData & Keys.Control) != 0) modifiers |= Modifiers.Ctrl;
        if ((keyData & Keys.Alt) != 0) modifiers |= Modifiers.Alt;
        if ((keyData & Keys.Shift) != 0) modifiers |= Modifiers.Shift;
        keys.Value = new Hotkey(modifiers, key);
        SetKeyCapture(false);
        hint.Text = $"已录入 {keys.Value}";
        return true;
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
        if (coordinate.SelectedIndex == (int)ClickCoordinate.TargetWindow)
        {
            var target = WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow());
            if (WindowsInput.TryGetWindowBounds(target.Window, out Rectangle bounds))
            {
                point = new Point(point.X - bounds.Left, point.Y - bounds.Top);
                hint.Text = $"已取窗口坐标 ({point.X}, {point.Y})。";
            }
            else
                hint.Text = "未能读取目标窗口，已使用屏幕坐标。";
        }
        else
            hint.Text = $"已取屏幕坐标 ({point.X}, {point.Y})。";
        x.Value = point.X;
        y.Value = point.Y;
    }

    private void ConfirmStep()
    {
        var chord = keys.Value;
        var step = (ActionKind)kind.SelectedIndex switch
        {
            ActionKind.Text => new MacroStep { Kind = ActionKind.Text,
                Text = useVariable.Checked ? "" : text.Text, Variable = useVariable.Checked ? textVariable.Text.Trim() : null },
            ActionKind.Keys => new MacroStep { Kind = ActionKind.Keys, Key = chord.Key, Modifiers = chord.Modifiers },
            ActionKind.Click => new MacroStep
            {
                Kind = ActionKind.Click, Button = (ClickButton)clickButton.SelectedIndex,
                Coordinate = (ClickCoordinate)coordinate.SelectedIndex, X = (int)x.Value, Y = (int)y.Value,
            },
            ActionKind.Wait => new MacroStep { Kind = ActionKind.Wait, Units = (int)wait.Value },
            ActionKind.Launch => new MacroStep { Kind = ActionKind.Launch, Executable = executable.Text.Trim() },
            ActionKind.LoopStart => new MacroStep { Kind = ActionKind.LoopStart, Repetitions = (int)count.Value },
            ActionKind.LoopEnd => new MacroStep { Kind = ActionKind.LoopEnd },
            _ => new MacroStep { Kind = ActionKind.Ai, Model = model.Text.Trim(), Prompt = prompt.Text, Variable = aiVariable.Text.Trim() },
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
            foreach (var option in options ?? Array.Empty<Control>())
                option.Dispose();
        }
        base.Dispose(disposing);
    }
}
