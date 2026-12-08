using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class MacroSettingsDialog : Form
{
    private static readonly TriggerKind[] TriggerTypes = [TriggerKind.Manual, TriggerKind.Key,
        TriggerKind.Interval, TriggerKind.Daily, TriggerKind.Foreground];
    private readonly ComboBox timing = Picker("时钟");
    private readonly ComboBox triggering = Picker("触发类型");
    private readonly NumericUpDown rate = new() { Minimum = 0.01M, Maximum = 100000, DecimalPlaces = 2, Value = 60,
        Width = 100, AccessibleName = "每秒频率" };
    private readonly NumericUpDown seconds = new() { Minimum = 1, Maximum = 86400, Value = 60, Width = 100,
        AccessibleName = "间隔秒" };
    private readonly DateTimePicker time = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm",
        ShowUpDown = true, Width = 90, AccessibleName = "每日触发时间" };
    private readonly TextBox counter = new() { Width = 300, AccessibleName = "外部计数文件" };
    private readonly TextBox target = new() { Width = 185, AccessibleName = "目标进程名" };
    private readonly TriggerBindingPicker binding = new();
    private readonly ComboBox mode = Picker("触发模式");
    private readonly Label targetLabel = Theme.Label("进程名（例如 notepad.exe）");
    private readonly ContextMenuStrip processMenu = new();
    private readonly Control rateRow;
    private readonly Control counterRow;
    private readonly Control intervalRow;
    private readonly Control dailyRow;
    private readonly Control targetRow;
    private readonly Control modeRow;
    private readonly Label status = Theme.Label("");
    private readonly Label bindingNote = Theme.Label("触发时拦截原按键。急停 Ctrl+Alt+Q 会停用全部触发器。", 8.8f);
    private readonly CheckBox program = new() { AutoSize = true, Text = "允许本机程序（CLI / MCP）运行保存后的宏" };

    private readonly CheckBox gShift = new() { AutoSize = true, Text = "G-Shift 层触发（仅在按住方案的 G-Shift 切换键时生效）" };
    private readonly CheckBox lockTarget = new() { AutoSize = true, Text = "锁定目标窗口（切换前台窗口时自动停止）" };
    internal bool LockTarget => lockTarget.Checked;

    internal MacroSettingsDialog(ClockSettings? settings, MacroTrigger? trigger, bool allowProgram, bool locked,
        MacroTrigger? schemeGShift = null)
    {
        Text = "时钟与触发设置";
        Font = Theme.UiFont(9.5f);
        ClientSize = new Size(585, 550);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Theme.Surface;

        timing.Items.AddRange(["系统单调时钟 · ms", "固定帧率 · FPS", "固定频率 · ticks/s", "外部计数文件 · ticks"]);
        triggering.Items.AddRange(["手动", "按键触发", "固定间隔", "每天指定时间", "目标应用进入前台"]);
        mode.Items.AddRange(["按下启动（Press）", "按住运行（Hold）", "按下切换（Toggle）"]);
        var browseCounter = Theme.Button("浏览…", subtle: true);
        browseCounter.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Title = "选择外部计数文件", Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*" };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                counter.Text = dialog.FileName;
        };
        var pickProcess = Theme.Button("选择运行中应用 ▾", subtle: true);
        pickProcess.Click += (_, _) => ShowRunningProcesses(pickProcess);
        Theme.SetCueBanner(target, "例如 notepad.exe");
        Theme.SetCueBanner(counter, "本地 UTF-8 计数文件路径");

        rateRow = Theme.Row(Theme.Label("每秒频率"), rate);
        counterRow = Theme.Row(Theme.Label("计数文件"), counter, browseCounter);
        intervalRow = Theme.Row(Theme.Label("间隔秒数"), seconds);
        dailyRow = Theme.Row(Theme.Label("Windows 本地时间"), time);
        targetRow = Theme.Row(targetLabel, target, pickProcess);
        modeRow = Theme.Row(Theme.Label("触发模式"), mode);

        var ok = Theme.Button("应用", primary: true);
        var cancel = Theme.Button("取消");
        cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = ok;
        CancelButton = cancel;
        status.ForeColor = Theme.Danger;
        bindingNote.ForeColor = Theme.Muted;
        var clockHint = Theme.Label("选择「宏时钟」的步骤使用此处时钟；保存并开启总开关后触发器生效。", 8.8f);
        clockHint.ForeColor = Theme.Muted;

        var buttons = Theme.Row(ok, cancel);
        buttons.FlowDirection = FlowDirection.RightToLeft;
        buttons.Controls.SetChildIndex(cancel, 0);

        if (schemeGShift is { IsInputBinding: true })
            gShift.Text = $"G-Shift 层触发（按住 {TriggerBinding.From(schemeGShift)} 时生效）";
        Controls.Add(Theme.Stack(new Padding(18),
            (Theme.Label("运行时钟", 10.5f, true), SizeType.AutoSize, 0),
            (timing, SizeType.AutoSize, 0),
            (rateRow, SizeType.AutoSize, 0),
            (counterRow, SizeType.AutoSize, 0),
            (Theme.Label("宏触发器", 10.5f, true), SizeType.AutoSize, 0),
            (triggering, SizeType.AutoSize, 0),
            (intervalRow, SizeType.AutoSize, 0),
            (dailyRow, SizeType.AutoSize, 0),
            (binding, SizeType.AutoSize, 0),
            (modeRow, SizeType.AutoSize, 0),
            (gShift, SizeType.AutoSize, 0),
            (targetRow, SizeType.AutoSize, 0),
            (bindingNote, SizeType.AutoSize, 0),
            (clockHint, SizeType.AutoSize, 0),
            (program, SizeType.AutoSize, 0),
            (lockTarget, SizeType.AutoSize, 0),
            (status, SizeType.Percent, 100),
            (buttons, SizeType.AutoSize, 0)));

        rate.Value = settings?.Kind is ClockKind.Frames or ClockKind.Ticks ? (decimal)settings.Rate : 60;
        counter.Text = settings?.CounterPath ?? "";
        seconds.Value = trigger?.Kind == TriggerKind.Interval ? trigger.Seconds : 60;
        time.Value = DateTime.Today.AddMinutes(trigger?.Kind == TriggerKind.Daily ? trigger.MinuteOfDay : 540);
        target.Text = trigger?.TargetExe ?? "";
        program.Checked = allowProgram;
        lockTarget.Checked = locked;
        gShift.Checked = trigger?.IsInputBinding == true && trigger.GShift;
        if (trigger?.UsesBinding == true)
            binding.Value = TriggerBinding.From(trigger);
        mode.SelectedIndex = trigger?.IsInputBinding == true ? (int)trigger.Mode : 0;
        binding.SelectionChanged += UpdateOptions;
        timing.SelectedIndexChanged += (_, _) => UpdateOptions();
        triggering.SelectedIndexChanged += (_, _) => UpdateOptions();
        timing.SelectedIndex = (int)(settings?.Kind ?? ClockKind.Milliseconds);
        triggering.SelectedIndex = Array.IndexOf(TriggerTypes, trigger?.UsesBinding == true ? TriggerKind.Key : trigger?.Kind ?? TriggerKind.Manual);
        ok.Click += (_, _) => Confirm();
    }

    private void ShowRunningProcesses(Control anchor)
    {
        processMenu.Items.Clear();
        int selfPid = Process.GetCurrentProcess().Id;
        var seen = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var proc in Process.GetProcesses().OrderBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (proc.Id == selfPid || proc.MainWindowHandle == IntPtr.Zero)
                        continue;
                    string exe = proc.ProcessName + ".exe";
                    if (!seen.Add(exe))
                        continue;
                    string title = proc.MainWindowTitle ?? "";
                    if (title.Length > 32)
                        title = title.Substring(0, 32) + "…";
                    string label = string.IsNullOrWhiteSpace(title) ? exe : $"{exe}  —  {title}";
                    string captured = exe;
                    processMenu.Items.Add(label, null, (_, _) => target.Text = captured);
                }
                catch { }
                finally { proc.Dispose(); }
            }
        }
        catch { }
        if (processMenu.Items.Count == 0)
            processMenu.Items.Add("未找到其他可见窗口进程").Enabled = false;
        processMenu.Show(anchor, new Point(0, anchor.Height));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            processMenu.Dispose();
        base.Dispose(disposing);
    }

    internal ClockSettings? Clock { get; private set; }
    internal MacroTrigger? Trigger { get; private set; }
    internal bool AllowProgram => program.Checked;

    private static ComboBox Picker(string title) => new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 205, AccessibleName = title,
    };

    private void UpdateOptions()
    {
        rateRow.Visible = (ClockKind)timing.SelectedIndex is ClockKind.Frames or ClockKind.Ticks;
        counterRow.Visible = (ClockKind)timing.SelectedIndex == ClockKind.CounterFile;
        var trigger = SelectedType;
        intervalRow.Visible = trigger == TriggerKind.Interval;
        dailyRow.Visible = trigger == TriggerKind.Daily;
        bool input = trigger == TriggerKind.Key;
        bool raw = input && binding.Value?.Kind != TriggerKind.Shortcut;
        binding.Visible = input;
        bindingNote.Visible = input;
        modeRow.Visible = raw;
        gShift.Visible = raw;
        targetRow.Visible = raw || trigger is TriggerKind.Interval or TriggerKind.Daily or TriggerKind.Foreground;
        targetLabel.Text = raw ? "进程名（可留空）" : "进程名（例如 notepad.exe）";
        bool pulse = binding.Value?.IsPulse == true;
        if (pulse)
            mode.SelectedIndex = (int)TriggerMode.Press;
        mode.Enabled = !pulse;
    }

    private TriggerKind SelectedType => triggering.SelectedIndex < 0 ? TriggerKind.Manual : TriggerTypes[triggering.SelectedIndex];

    private void Confirm()
    {
        var timingKind = (ClockKind)timing.SelectedIndex;
        var selected = SelectedType;
        if (selected == TriggerKind.Key && binding.Value is not { IsValid: true, IsEmergency: false })
        {
            status.Text = "请录入或选择一个快捷键。";
            return;
        }
        var clock = new ClockSettings { Kind = timingKind, Rate = (double)rate.Value,
            CounterPath = timingKind == ClockKind.CounterFile ? counter.Text.Trim() : null };
        var trigger = selected == TriggerKind.Key ? binding.Value!.Value.ToTrigger() : new MacroTrigger { Kind = selected };
        trigger.Mode = trigger.IsInputBinding ? (TriggerMode)mode.SelectedIndex : TriggerMode.Press;
        trigger.GShift = trigger.IsInputBinding && gShift.Checked;
        trigger.Seconds = (int)seconds.Value;
        trigger.MinuteOfDay = (int)time.Value.TimeOfDay.TotalMinutes;
        trigger.TargetExe = trigger.Kind is TriggerKind.Manual or TriggerKind.Shortcut ? null : target.Text.Trim();
        if (!clock.IsValid() || !trigger.IsValid())
        {
            status.Text = "请检查时钟参数、快捷键或目标进程名称。";
            return;
        }
        Clock = clock;
        Trigger = trigger;
        DialogResult = DialogResult.OK;
    }
}
