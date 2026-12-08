using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class MacroStepDialog : Form, IMessageFilter
{
    // The combo used to be indexed by the raw ActionKind value, which made any
    // filter shift every entry. The visible kinds are now an explicit list; a
    // caller can narrow it (for example inside a parallel lane) without the
    // dialog's index arithmetic drifting. Groups are authored in
    // ParallelGroupDialog, so Parallel is never a step this dialog can build.
    internal static readonly ActionKind[] StandardKinds =
    [
        ActionKind.Text, ActionKind.Keys, ActionKind.KeyDown, ActionKind.KeyUp, ActionKind.Click,
        ActionKind.Wait, ActionKind.Launch, ActionKind.LoopStart, ActionKind.LoopEnd, ActionKind.Ai,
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
    private readonly MacroKeyPicker keys;
    private readonly ComboBox clickButton = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 94, AccessibleName = "鼠标按钮",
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
    private readonly Button captureFrom = Theme.Button("3 秒后取起点");
    private readonly Button captureKeys = Theme.Button("录入按键");
    private readonly Button accept = Theme.Button("确定", primary: true);
    private readonly Panel clickOptions = new() { Dock = DockStyle.Fill };
    private readonly Panel delayOptions = new() { Dock = DockStyle.Fill };
    private readonly Control[] options;
    private readonly Timer captureTimer = new() { Interval = 80 };
    private readonly Stopwatch captureClock = new();
    private readonly string unit;
    private readonly ActionKind[] kinds;
    private bool waitingForKeys;
    private bool capturingStartPoint;
    private Keys recordedMessageKey;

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
        ClientSize = new Size(620, 440);
        BackColor = Theme.Surface;
        Font = Theme.UiFont(9.5f);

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

        // Quick wait duration preset chips
        var waitPresetRow = Theme.Row(Theme.Label("常用时长：", 9f));
        ((Label)waitPresetRow.Controls[0]).ForeColor = Theme.Muted;
        ((Label)waitPresetRow.Controls[0]).Margin = new Padding(0, 6, 4, 0);
        foreach (var (labelText, ms) in new[] { ("50ms", 50), ("100ms", 100), ("250ms", 250), ("500ms", 500), ("1s", 1000), ("2s", 2000) })
        {
            var chip = Theme.Button(labelText, subtle: true);
            chip.MinimumSize = new Size(46, 26);
            chip.Font = Theme.UiFont(8.5f);
            chip.Padding = new Padding(6, 0, 6, 0);
            int val = ms;
            chip.Click += (_, _) =>
            {
                timeUnit.SelectedIndex = (int)TimeUnit.Milliseconds;
                wait.Value = Math.Min(wait.Maximum, Math.Max(wait.Minimum, val));
            };
            waitPresetRow.Controls.Add(chip);
        }
        delayOptions.Controls.Add(waitPresetRow);

        Controls.Add(Theme.Stack(new Padding(18),
            (kind, SizeType.AutoSize, 0),
            (hint, SizeType.Absolute, 36),
            (editor, SizeType.Percent, 100),
            (durationRow, SizeType.AutoSize, 0), (repeatRow, SizeType.AutoSize, 0),
            (unitRow, SizeType.AutoSize, 0), (buttons, SizeType.AutoSize, 0)));

        hint.ForeColor = Theme.Muted;
        hint.AutoSize = false;
        hint.Dock = DockStyle.Fill;
        hint.TextAlign = ContentAlignment.MiddleLeft;
        hint.Margin = new Padding(0, 4, 0, 2);
        editor.Padding = new Padding(0, 0, 0, 8);
        clickOptions.Controls.Add(Theme.Stack(Padding.Empty,
            (fromRow, SizeType.AutoSize, 0), (wheelRow, SizeType.AutoSize, 0),
            (Theme.Row(clickButton, coordinate, Theme.Label("X"), x, Theme.Label("Y"), y), SizeType.AutoSize, 0),
            (Theme.Row(captureFrom, capture), SizeType.AutoSize, 0)));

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
        keys = new MacroKeyPicker(captureKeys);
        captureKeys.ImeMode = ImeMode.Disable;
        keys.ModeChanged += () =>
        {
            SetKeyCapture(false);
            hint.Text = KeyHint;
        };
        var keyOptions = Theme.Stack(Padding.Empty, (keys, SizeType.AutoSize, 0));
        options = [textOptions, keyOptions, clickOptions, delayOptions, Theme.Row(executable, browse),
            Theme.Row(count, Theme.Label("次")), Theme.Label("返回最近的循环开始。"), aiOptions,
            keyOptions, keyOptions, clickOptions, clickOptions, clickOptions, clickOptions, clickOptions];
        kind.Items.AddRange(kinds.Select(value => (object)new MacroStep { Kind = value }.TypeName).ToArray());
        clickButton.Items.AddRange(Enum.GetValues(typeof(ClickButton)).Cast<ClickButton>()
            .Select(value => (object)MacroStep.ButtonName(value)).ToArray());
        coordinate.Items.AddRange(["屏幕", "目标窗口", "当前位置"]);

        clickButton.SelectedIndex = (int)(original?.Button ?? ClickButton.Left);
        coordinate.SelectedIndex = (int)(original?.Coordinate ?? ClickCoordinate.Screen);
        coordinate.SelectedIndexChanged += (_, _) => UpdateClickPosition();
        clickButton.SelectionChangeCommitted += (_, _) =>
        {
            if ((ClickButton)clickButton.SelectedIndex is ClickButton.XButton1 or ClickButton.XButton2)
                coordinate.SelectedIndex = (int)ClickCoordinate.CurrentPosition;
        };
        kind.SelectedIndexChanged += (_, _) => ShowEditor();
        capture.Click += (_, _) => StartCapture(forStartPoint: false);
        captureFrom.Click += (_, _) => StartCapture(forStartPoint: true);
        captureKeys.Click += (_, _) =>
        {
            SetKeyCapture(!waitingForKeys);
            if (waitingForKeys)
                captureKeys.Focus();
        };
        Deactivate += (_, _) => SetKeyCapture(false);
        FormClosed += (_, _) => SetKeyCapture(false);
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
            if (original.IsKeyAction)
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
        FocusPrimaryInput();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.Enter) && !waitingForKeys && accept.Enabled)
        {
            ConfirmStep();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void FocusPrimaryInput()
    {
        var selected = KindAt(kind.SelectedIndex);
        Control target = selected switch
        {
            ActionKind.Text => useVariable.Checked ? textVariable : text,
            ActionKind.Keys or ActionKind.KeyDown or ActionKind.KeyUp => captureKeys,
            ActionKind.Wait => wait,
            ActionKind.LoopStart => count,
            ActionKind.Launch => executable,
            ActionKind.Ai => string.IsNullOrWhiteSpace(model.Text) ? model : prompt,
            _ => kind,
        };
        ActiveControl = target;
        if (target is NumericUpDown nud)
            nud.Select(0, nud.Text.Length);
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
        int height = selected switch
        {
            ActionKind.Text or ActionKind.Ai => 440,
            ActionKind.Drag => 345,
            ActionKind.Click => 315,
            ActionKind.Keys => 305,
            ActionKind.MouseDown or ActionKind.MouseUp or ActionKind.Move or ActionKind.Wheel => 285,
            ActionKind.Wait => 255,
            ActionKind.KeyDown or ActionKind.KeyUp => 245,
            _ => 215,
        };
        ClientSize = new Size(ClientSize.Width, (height * DeviceDpi + 48) / 96);
        repeatRow.Visible = selected is ActionKind.Keys or ActionKind.Click;
        durationRow.Visible = selected is ActionKind.Move or ActionKind.Drag or ActionKind.Wait;
        unitRow.Visible = selected is ActionKind.Keys or ActionKind.Click or ActionKind.Move or ActionKind.Drag or ActionKind.Wait;
        wait.Minimum = selected == ActionKind.Wait ? 1 : 0;
        fromRow.Visible = selected == ActionKind.Drag;
        wheelRow.Visible = selected == ActionKind.Wheel;
        clickButton.Visible = selected is ActionKind.Click or ActionKind.MouseDown or ActionKind.MouseUp;
        hint.Text = selected switch
        {
            ActionKind.Text => "输入固定文字，或引用此前 AI 动作产生的变量（Ctrl+Enter 确定）。",
            ActionKind.Keys or ActionKind.KeyDown or ActionKind.KeyUp => KeyHint,
            ActionKind.Wait => $"设置等待量，当前时钟单位为 {unit}。",
            ActionKind.Launch => "选择本地 EXE。后续输入会使用该进程的前台窗口。",
            ActionKind.LoopStart => "设置重复次数，并在循环末尾放置「循环结束」。",
            ActionKind.LoopEnd => "配对后回到循环开始，直到达到设置的次数。",
            ActionKind.Ai => "本机 Ollama 生成文字，结果写入本次运行的变量（Ctrl+Enter 确定）。",
            _ => ActionCatalog.Get(selected).Description,
        };
        UpdateClickPosition();
        editor.Controls.Add(options[(int)selected]);
        AcceptButton = selected is ActionKind.Text or ActionKind.Ai ? null : accept;
        if (IsHandleCreated)
            FocusPrimaryInput();
    }

    private void UpdateClickPosition()
    {
        var selected = KindAt(kind.SelectedIndex);
        bool buttonAction = selected is ActionKind.Click or ActionKind.MouseDown or ActionKind.MouseUp;
        bool pointerAction = buttonAction || selected is ActionKind.Move or ActionKind.Drag or ActionKind.Wheel;
        if (!pointerAction)
            return;
        if (!buttonAction && coordinate.Items.Count == 3)
        {
            if (coordinate.SelectedIndex == (int)ClickCoordinate.CurrentPosition)
                coordinate.SelectedIndex = (int)ClickCoordinate.Screen;
            coordinate.Items.RemoveAt((int)ClickCoordinate.CurrentPosition);
        }
        else if (buttonAction && coordinate.Items.Count == 2)
            coordinate.Items.Add("当前位置");

        bool current = coordinate.SelectedIndex == (int)ClickCoordinate.CurrentPosition;
        x.Enabled = y.Enabled = !current;
        capture.Visible = !current;
        captureFrom.Visible = !current && selected == ActionKind.Drag;
        capture.Text = selected == ActionKind.Drag ? "3 秒后取终点" : "3 秒后取坐标";
        if (buttonAction)
            hint.Text = (ClickCoordinate)coordinate.SelectedIndex switch
            {
                ClickCoordinate.CurrentPosition => "在当前目标窗口发送鼠标键，鼠标指针保持原位。",
                ClickCoordinate.TargetWindow => "坐标相对目标窗口左上角，适合窗口移动或分辨率变化。",
                _ => "输入屏幕坐标，或点下方取点按钮（取点时按 Space 可立即捕获）。",
            };
    }

    private string KeyHint => keys.IsCombination
        ? "按住修饰键再按主键，或在下方手动选择。"
        : $"{ActionCatalog.Get(KindAt(kind.SelectedIndex)).Description}。可手动选键或录入。";

    private void SetKeyCapture(bool listening)
    {
        if (waitingForKeys == listening)
            return;
        waitingForKeys = listening;
        recordedMessageKey = Keys.None;
        captureKeys.Text = listening ? "等待按键… (取消)" : "录入按键";
        captureKeys.BackColor = listening ? Theme.Accent : Theme.Surface;
        captureKeys.ForeColor = listening ? Theme.OnAccent : Theme.Text;
        captureKeys.FlatAppearance.BorderColor = listening ? Theme.Accent : Theme.Border;
        accept.Enabled = !listening;
        if (listening)
            Application.AddMessageFilter(this);
        else
            Application.RemoveMessageFilter(this);
        hint.ForeColor = listening ? Theme.Accent : Theme.Muted;
        hint.Text = listening && !keys.IsCombination ? "请按下目标键（Tab、Enter、Esc 均可直接录入）。" : KeyHint;
    }

    public bool PreFilterMessage(ref Message message)
    {
        if (!waitingForKeys || message.Msg is not (0x0100 or 0x0101 or 0x0104 or 0x0105))
            return false;
        var control = Control.FromChildHandle(message.HWnd);
        if (control != this && (control is null || !Contains(control)))
            return false;

        var messageKey = (Keys)message.WParam.ToInt32();
        if (message.Msg is 0x0101 or 0x0105)
        {
            if (recordedMessageKey != Keys.None && recordedMessageKey == messageKey)
                FinishKeyCapture();
            else if (!keys.IsCombination && recordedMessageKey == Keys.None && messageKey == Keys.PrintScreen)
            {
                keys.Value = new Hotkey(0, Keys.PrintScreen);
                FinishKeyCapture();
            }
            return true;
        }
        if (recordedMessageKey != Keys.None)
            return true;

        var key = MacroKeys.FromMessage(messageKey, unchecked((int)message.LParam.ToInt64()));
        if (!MacroKeys.IsSupported(key))
        {
            hint.Text = "这个键暂不支持，请试另一个键或点击「取消录入」。";
            return true;
        }

        Modifiers modifiers = 0;
        if (keys.IsCombination)
        {
            if (MacroKeys.IsModifier(key))
                return true;
            var held = ModifierKeys;
            if ((held & Keys.Control) != 0) modifiers |= Modifiers.Ctrl;
            if ((held & Keys.Alt) != 0) modifiers |= Modifiers.Alt;
            if ((held & Keys.Shift) != 0) modifiers |= Modifiers.Shift;
            if (WindowsInput.IsDown(Keys.LWin) || WindowsInput.IsDown(Keys.RWin)) modifiers |= Modifiers.Win;
            if (modifiers == 0)
            {
                hint.Text = "请按住至少一个修饰键，再按主键。";
                return true;
            }
        }
        keys.Value = new Hotkey(modifiers, key);
        if (key == Keys.Pause)
            FinishKeyCapture();
        else
        {
            recordedMessageKey = messageKey;
            hint.Text = $"松开 {Hotkey.KeyName(key)} 完成录入。";
        }
        return true;
    }

    private void FinishKeyCapture()
    {
        SetKeyCapture(false);
        hint.Text = $"已录入 {keys.Value}";
    }

    private void StartCapture(bool forStartPoint)
    {
        capturingStartPoint = forStartPoint;
        captureClock.Restart();
        capture.Enabled = false;
        captureFrom.Enabled = false;
        kind.Enabled = false;
        accept.Enabled = false;
        hint.ForeColor = Theme.Accent;
        hint.Text = $"移动鼠标到{(forStartPoint ? "起点" : "目标")}位置 · 3.0 秒后自动取点 · 按 Space 立即取点 · Esc 取消";
        captureTimer.Start();
    }

    private void CapturePosition()
    {
        bool canceled = WindowsInput.IsDown(Keys.Escape);
        bool instant = captureClock.ElapsedMilliseconds >= 250 && WindowsInput.IsDown(Keys.Space);
        Point raw = Cursor.Position;
        Point preview = raw;
        bool windowMode = coordinate.SelectedIndex == (int)ClickCoordinate.TargetWindow;
        bool hasWindow = true;
        if (windowMode)
        {
            var target = WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow());
            if (WindowsInput.TryGetWindowBounds(target.Window, out Rectangle bounds))
                preview = new Point(raw.X - bounds.Left, raw.Y - bounds.Top);
            else
                hasWindow = false;
        }
        if (!canceled && !instant && captureClock.ElapsedMilliseconds < 3000)
        {
            double remain = Math.Max(0, (3000 - captureClock.ElapsedMilliseconds) / 1000.0);
            string coordText = hasWindow ? $"({preview.X}, {preview.Y})" : "未识别窗口";
            hint.Text = $"倒计时 {remain:0.0} 秒 · 当前{coordText} · 按 Space 立即取点 · Esc 取消";
            return;
        }

        captureTimer.Stop();
        kind.Enabled = true;
        accept.Enabled = true;
        capture.Enabled = true;
        captureFrom.Enabled = true;
        hint.ForeColor = Theme.Muted;
        if (canceled)
        {
            hint.Text = "已取消取点。";
            return;
        }
        if (windowMode && !hasWindow)
        {
            hint.ForeColor = Theme.Danger;
            hint.Text = "未能读取目标窗口，请重新取点。";
            return;
        }
        string label = capturingStartPoint ? "起点" : (KindAt(kind.SelectedIndex) == ActionKind.Drag ? "终点" : "");
        hint.ForeColor = Theme.Success;
        hint.Text = windowMode
            ? $"已取窗口{label}坐标 ({preview.X}, {preview.Y})。"
            : $"已取屏幕{label}坐标 ({preview.X}, {preview.Y})。";
        if (capturingStartPoint)
        {
            fromX.Value = preview.X;
            fromY.Value = preview.Y;
        }
        else
        {
            x.Value = preview.X;
            y.Value = preview.Y;
        }
    }

    private void ConfirmStep()
    {
        var chord = keys.Value;
        var selected = KindAt(kind.SelectedIndex);
        if (selected is ActionKind.Keys or ActionKind.KeyDown or ActionKind.KeyUp)
        {
            if (chord.Key == Keys.None)
            {
                hint.Text = "请选择或录入一个按键。";
                return;
            }
            if (keys.IsCombination && (chord.Modifiers == 0 || WindowsInput.Chord(chord.Modifiers, chord.Key).Count == 1))
            {
                hint.Text = "组合键需要至少两个不同的键。";
                return;
            }
        }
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
            if (waitingForKeys)
                SetKeyCapture(false);
            captureTimer.Dispose();
            foreach (var option in (options ?? Array.Empty<Control>()).Distinct())
                option.Dispose();
        }
        base.Dispose(disposing);
    }
}
