using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class MacroStepDialog : Form
{
    // The combo used to be indexed by the raw ActionKind value, which made any
    // filter shift every entry. The visible kinds are now an explicit list; a
    // caller can narrow it (for example inside a parallel lane) without the
    // dialog's index arithmetic drifting. Groups are authored in
    // ParallelGroupDialog, so Parallel is never a step this dialog can build.
    internal static readonly ActionKind[] StandardKinds =
    [
        ActionKind.Text, ActionKind.Keys, ActionKind.Click, ActionKind.Wait, ActionKind.Launch,
        ActionKind.LoopStart, ActionKind.LoopEnd, ActionKind.Ai, ActionKind.KeyDown, ActionKind.KeyUp,
        ActionKind.MouseDown, ActionKind.MouseUp, ActionKind.Move, ActionKind.Wheel, ActionKind.Drag,
    ];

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
    private readonly NumericUpDown fromX = Coordinate("起点 X");
    private readonly NumericUpDown fromY = Coordinate("起点 Y");
    private readonly NumericUpDown hold = Number("按住", 0, int.MaxValue, 0);
    private readonly NumericUpDown repeat = Number("次数", 1, 1000, 1);
    private readonly NumericUpDown interval = Number("间隔", 0, int.MaxValue, 0);
    private readonly NumericUpDown delta = Number("滚轮增量", -12000, 12000, 120);
    private readonly ComboBox timeUnit = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 145, AccessibleName = "时间单位" };
    private readonly Control repeatRow, unitRow, fromRow, wheelRow, durationRow;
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
    private readonly ActionKind[] kinds;
    private bool waitingForKeys;

    internal MacroStepDialog(MacroStep? original, ActionKind initial, string unit, IReadOnlyList<ActionKind>? allowed = null)
    {
        this.unit = unit;
        kinds = (allowed ?? StandardKinds).Distinct().ToArray();
        if (original is not null && !kinds.Contains(original.Kind))
            kinds = [.. kinds, original.Kind];
        Text = original is null ? "添加动作" : "编辑动作";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(615, 465);
        BackColor = Color.White;
        Font = new Font("Segoe UI", 10F);

        var cancel = Theme.Button("取消");
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        var buttons = Theme.Row(accept, cancel);
        buttons.FlowDirection = FlowDirection.RightToLeft;
        buttons.Controls.SetChildIndex(cancel, 0);
        repeatRow = Theme.Row(Theme.Label("按住"), hold, Theme.Label("次数"), repeat, Theme.Label("间隔"), interval);
        unitRow = Theme.Row(Theme.Label("时间单位"), timeUnit);
        timeUnit.Items.AddRange(["毫秒", $"宏时钟（{unit}）"]);
        timeUnit.SelectedIndex = (int)(original?.Unit ?? (unit == "ms" ? TimeUnit.Milliseconds : TimeUnit.Clock));
        durationRow = Theme.Row(Theme.Label("时长"), wait);
        fromRow = Theme.Row(Theme.Label("起点 X"), fromX, Theme.Label("起点 Y"), fromY);
        delta.Increment = 120;
        wheelRow = Theme.Row(Theme.Label("滚轮增量（120 为一格）"), delta);
        Controls.Add(Theme.Stack(new Padding(18),
            (kind, SizeType.AutoSize, 0),
            (hint, SizeType.Absolute, 34),
            (editor, SizeType.Percent, 100),
            (durationRow, SizeType.AutoSize, 0), (repeatRow, SizeType.AutoSize, 0),
            (unitRow, SizeType.AutoSize, 0), (buttons, SizeType.AutoSize, 0)));

        hint.ForeColor = Theme.Muted;
        hint.Margin = new Padding(0, 6, 0, 0);
        editor.Padding = new Padding(0, 0, 0, 12);
        clickOptions.Controls.Add(Theme.Stack(Padding.Empty,
            (fromRow, SizeType.AutoSize, 0), (wheelRow, SizeType.AutoSize, 0),
            (Theme.Row(clickButton, coordinate, Theme.Label("X"), x, Theme.Label("Y"), y), SizeType.AutoSize, 0),
            (Theme.Row(capture), SizeType.AutoSize, 0)));

        var variableOptions = Theme.Row(useVariable, textVariable);
        var paste = Theme.Button("从剪贴板粘贴");
        var textLength = Theme.Label("已隐藏 · 0 个字符");
        text.TextChanged += (_, _) => textLength.Text = $"已隐藏 · {text.TextLength} 个字符";
        paste.Click += (_, _) => PasteText();
        var textOptions = Theme.Stack(Padding.Empty, (variableOptions, SizeType.AutoSize, 0),
            (text, SizeType.Percent, 100), (Theme.Row(paste, textLength), SizeType.AutoSize, 0));
        useVariable.CheckedChanged += (_, _) =>
        {
            text.Enabled = !useVariable.Checked;
            textVariable.Enabled = useVariable.Checked;
            paste.Enabled = textLength.Enabled = !useVariable.Checked;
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
            Theme.Row(count, Theme.Label("次")), Theme.Label("返回最近的循环开始。"), aiOptions,
            keyOptions, keyOptions, clickOptions, clickOptions, clickOptions, clickOptions, clickOptions];
        kind.Items.AddRange(kinds.Select(value => (object)new MacroStep { Kind = value }.TypeName).ToArray());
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
            if (original.IsChord)
                keys.Value = new Hotkey(original.Modifiers, original.Key);
            x.Value = original.X;
            y.Value = original.Y;
            fromX.Value = original.FromX;
            fromY.Value = original.FromY;
            hold.Value = original.IsRepeatable ? original.Hold : 0;
            repeat.Value = original.IsRepeatable ? original.Repeat : 1;
            interval.Value = original.IsRepeatable ? original.Interval : 0;
            delta.Value = original.Kind == ActionKind.Wheel ? original.Delta : 120;
            if (original.Kind is ActionKind.Wait or ActionKind.Move or ActionKind.Drag)
            {
                wait.Minimum = original.Kind == ActionKind.Wait ? 1 : 0;
                wait.Value = original.Duration;
            }
            if (original.Kind == ActionKind.LoopStart)
                count.Value = original.Repetitions;
        }
        else
        {
            wait.Value = unit == "ms" ? 250 : 1;
        }
        kind.SelectedIndex = Math.Max(0, Array.IndexOf(kinds, original?.Kind ?? initial));
        ActiveControl = kind;
    }

    internal MacroStep? Result { get; private set; }

    private static NumericUpDown Number(string label, int minimum, int maximum, int value) => new()
    {
        Minimum = minimum, Maximum = maximum, Value = value, Width = 90, AccessibleName = label,
    };

    private static NumericUpDown Coordinate(string label) => new()
    {
        Minimum = int.MinValue, Maximum = int.MaxValue,
        Width = 96, AccessibleName = label,
    };

    private ActionKind KindAt(int index) => index >= 0 && index < kinds.Length ? kinds[index] : kinds[0];

    private void PasteText()
    {
        string content;
        try
        {
            content = Clipboard.GetText(TextDataFormat.UnicodeText);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            hint.Text = "暂时无法读取剪贴板，请重试。";
            return;
        }
        if (content.Length == 0)
        {
            hint.Text = "剪贴板没有文字。";
            return;
        }
        if (text.TextLength != 0 && MessageBox.Show(this,
            $"用剪贴板文字替换当前的 {text.TextLength} 个字符？", "从剪贴板粘贴", MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        text.Text = content;
        text.Focus();
        text.SelectionStart = text.TextLength;
    }

    private void ShowEditor()
    {
        SetKeyCapture(false);
        editor.Controls.Clear();
        ActionKind selected = KindAt(kind.SelectedIndex);
        repeatRow.Visible = selected is ActionKind.Keys or ActionKind.Click;
        durationRow.Visible = selected is ActionKind.Move or ActionKind.Drag or ActionKind.Wait;
        unitRow.Visible = selected is ActionKind.Keys or ActionKind.Click or ActionKind.Move or ActionKind.Drag or ActionKind.Wait;
        wait.Minimum = selected == ActionKind.Wait ? 1 : 0;
        fromRow.Visible = selected == ActionKind.Drag;
        wheelRow.Visible = selected == ActionKind.Wheel;
        clickButton.Visible = selected is ActionKind.Click or ActionKind.MouseDown or ActionKind.MouseUp;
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
            ActionKind.Ai => "本机 Ollama 生成文字，结果写入本次运行的变量。",
            _ => ActionCatalog.Get(selected).Description,
        };
        editor.Controls.Add(options[(int)selected]);
        AcceptButton = selected is ActionKind.Text or ActionKind.Ai ? null : accept;
    }

    private void SetKeyCapture(bool listening)
    {
        waitingForKeys = listening;
        captureKeys.Text = listening ? "取消录入" : "按键录入";
        if (listening)
            hint.Text = "请按下要录入的组合键，Esc 取消。";
        else if (KindAt(kind.SelectedIndex) == ActionKind.Keys)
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
            {
                hint.Text = "未能读取目标窗口，请重新取点。";
                return;
            }
        }
        else
            hint.Text = $"已取屏幕坐标 ({point.X}, {point.Y})。";
        x.Value = point.X;
        y.Value = point.Y;
    }

    private void ConfirmStep()
    {
        var chord = keys.Value;
        var selected = KindAt(kind.SelectedIndex);
        var step = selected switch
        {
            ActionKind.Text => new MacroStep { Kind = ActionKind.Text,
                Text = useVariable.Checked ? "" : text.Text, Variable = useVariable.Checked ? textVariable.Text.Trim() : null },
            ActionKind.Keys or ActionKind.KeyDown or ActionKind.KeyUp => new MacroStep { Kind = selected, Key = chord.Key, Modifiers = chord.Modifiers },
            ActionKind.Click or ActionKind.MouseDown or ActionKind.MouseUp or ActionKind.Move or ActionKind.Drag or ActionKind.Wheel => new MacroStep
            {
                Kind = selected, FromX = (int)fromX.Value, FromY = (int)fromY.Value,
                Delta = selected == ActionKind.Wheel ? (int)delta.Value : 0, Button = (ClickButton)clickButton.SelectedIndex,
                Coordinate = (ClickCoordinate)coordinate.SelectedIndex, X = (int)x.Value, Y = (int)y.Value,
            },
            ActionKind.Wait => new MacroStep { Kind = ActionKind.Wait },
            ActionKind.Launch => new MacroStep { Kind = ActionKind.Launch, Executable = executable.Text.Trim() },
            ActionKind.LoopStart => new MacroStep { Kind = ActionKind.LoopStart, Repetitions = (int)count.Value },
            ActionKind.LoopEnd => new MacroStep { Kind = ActionKind.LoopEnd },
            ActionKind.Ai => new MacroStep { Kind = ActionKind.Ai, Model = model.Text.Trim(), Prompt = prompt.Text, Variable = aiVariable.Text.Trim() },
            _ => throw new InvalidOperationException("未知动作类型。"),
        };
        if (step.IsRepeatable)
        {
            step.Hold = (int)hold.Value;
            step.Repeat = (int)repeat.Value;
            step.Interval = (int)interval.Value;
        }
        step.Unit = (TimeUnit)timeUnit.SelectedIndex;
        if (selected is ActionKind.Wait or ActionKind.Drag or ActionKind.Move)
            step.Milliseconds = (int)wait.Value;
        if (!step.IsValid())
        {
            hint.Text = selected switch
            {
                ActionKind.Drag => "请检查坐标，拖拽起点和终点须不同。",
                ActionKind.Wheel => "请检查坐标，滚轮增量须为非零的 120 整数倍。",
                _ => "请检查此动作的内容和参数。",
            };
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
            foreach (var option in (options ?? Array.Empty<Control>()).Distinct())
                option.Dispose();
        }
        base.Dispose(disposing);
    }
}
