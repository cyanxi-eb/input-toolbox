using System;
using System.Drawing;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class MacroSettingsDialog : Form
{
    private readonly ComboBox timing = Picker("时钟");
    private readonly ComboBox triggering = Picker("触发类型");
    private readonly NumericUpDown rate = new() { Minimum = 0.01M, Maximum = 100000, DecimalPlaces = 2, Value = 60,
        Width = 100, AccessibleName = "每秒频率" };
    private readonly NumericUpDown seconds = new() { Minimum = 1, Maximum = 86400, Value = 60, Width = 100,
        AccessibleName = "间隔秒" };
    private readonly DateTimePicker time = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm",
        ShowUpDown = true, Width = 90, AccessibleName = "每日触发时间" };
    private readonly TextBox counter = new() { Width = 355, AccessibleName = "外部计数文件" };
    private readonly TextBox target = new() { Width = 180, AccessibleName = "目标进程名" };
    private readonly ChordPicker shortcut = new(Hotkey.AvailableKeys);
    private readonly Panel clockOptions = new() { Dock = DockStyle.Fill };
    private readonly Panel triggerOptions = new() { Dock = DockStyle.Fill };
    private readonly Control rateRow;
    private readonly Control counterRow;
    private readonly Control shortcutRow;
    private readonly Control intervalRow;
    private readonly Control dailyRow;
    private readonly Control targetRow;
    private readonly Label status = Theme.Label("");
    private readonly CheckBox program = new() { AutoSize = true, Text = "允许本机程序运行保存后的宏" };

    private readonly CheckBox lockTarget = new() { AutoSize = true, Text = "锁定目标窗口（切换前台时停止）" };
    internal bool LockTarget => lockTarget.Checked;

    internal MacroSettingsDialog(ClockSettings? settings, MacroTrigger? trigger, bool allowProgram, bool locked)
    {
        Text = "时钟与触发";
        Font = new Font("Segoe UI", 10F);
        ClientSize = new Size(545, 465);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Color.White;

        timing.Items.AddRange(["系统单调时钟 · ms", "固定帧率 · FPS", "固定频率 · ticks/s", "外部计数文件 · ticks"]);
        triggering.Items.AddRange(["手动", "独立全局快捷键", "固定间隔", "每天指定时间", "目标应用进入前台"]);
        rateRow = Theme.Row(Theme.Label("每秒频率"), rate);
        counterRow = Theme.Row(Theme.Label("计数文件"), counter);
        clockOptions.Controls.Add(Theme.Stack(Padding.Empty, (rateRow, SizeType.AutoSize, 0),
            (counterRow, SizeType.AutoSize, 0)));

        shortcutRow = Theme.Row(shortcut);
        intervalRow = Theme.Row(Theme.Label("间隔秒数"), seconds);
        dailyRow = Theme.Row(Theme.Label("Windows 本地时间"), time);
        targetRow = Theme.Row(Theme.Label("进程名（例如 notepad.exe）"), target);
        triggerOptions.Controls.Add(Theme.Stack(Padding.Empty, (shortcutRow, SizeType.AutoSize, 0),
            (intervalRow, SizeType.AutoSize, 0), (dailyRow, SizeType.AutoSize, 0), (targetRow, SizeType.AutoSize, 0)));

        var ok = Theme.Button("应用", primary: true);
        var cancel = Theme.Button("取消");
        cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = ok;
        CancelButton = cancel;
        status.ForeColor = Theme.Accent;
        Controls.Add(Theme.Stack(new Padding(18),
            (Theme.Label("运行时钟", 12, true), SizeType.AutoSize, 0),
            (timing, SizeType.AutoSize, 0), (clockOptions, SizeType.Absolute, 58),
            (Theme.Label("宏触发器", 12, true), SizeType.AutoSize, 0),
            (triggering, SizeType.AutoSize, 0), (triggerOptions, SizeType.Absolute, 78),
            (Theme.Label("选择「宏时钟」的步骤使用此处的时钟。启用方案后，已保存的触发设置才会生效。"), SizeType.AutoSize, 0),
            (program, SizeType.AutoSize, 0), (lockTarget, SizeType.AutoSize, 0),
            (status, SizeType.Percent, 100),
            (Theme.Row(ok, cancel), SizeType.AutoSize, 0)));

        rate.Value = settings?.Kind is ClockKind.Frames or ClockKind.Ticks ? (decimal)settings.Rate : 60;
        counter.Text = settings?.CounterPath ?? "";
        seconds.Value = trigger?.Kind == TriggerKind.Interval ? trigger.Seconds : 60;
        time.Value = DateTime.Today.AddMinutes(trigger?.Kind == TriggerKind.Daily ? trigger.MinuteOfDay : 540);
        target.Text = trigger?.TargetExe ?? "";
        program.Checked = allowProgram;
        lockTarget.Checked = locked;
        shortcut.Value = trigger?.Kind == TriggerKind.Shortcut ? new Hotkey(trigger.Modifiers, trigger.Key) : Hotkey.MacroDefault;
        timing.SelectedIndexChanged += (_, _) => UpdateOptions();
        triggering.SelectedIndexChanged += (_, _) => UpdateOptions();
        timing.SelectedIndex = (int)(settings?.Kind ?? ClockKind.Milliseconds);
        triggering.SelectedIndex = (int)(trigger?.Kind ?? TriggerKind.Manual);
        ok.Click += (_, _) => Confirm();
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
        var trigger = (TriggerKind)triggering.SelectedIndex;
        shortcutRow.Visible = trigger == TriggerKind.Shortcut;
        intervalRow.Visible = trigger == TriggerKind.Interval;
        dailyRow.Visible = trigger == TriggerKind.Daily;
        targetRow.Visible = trigger is TriggerKind.Interval or TriggerKind.Daily or TriggerKind.Foreground;
    }

    private void Confirm()
    {
        var chord = shortcut.Value;
        var timingKind = (ClockKind)timing.SelectedIndex;
        var triggerKind = (TriggerKind)triggering.SelectedIndex;
        var clock = new ClockSettings { Kind = timingKind, Rate = (double)rate.Value,
            CounterPath = timingKind == ClockKind.CounterFile ? counter.Text.Trim() : null };
        var trigger = new MacroTrigger
        {
            Kind = triggerKind, Modifiers = triggerKind == TriggerKind.Shortcut ? chord.Modifiers : 0,
            Key = triggerKind == TriggerKind.Shortcut ? chord.Key : Keys.None,
            Seconds = (int)seconds.Value, MinuteOfDay = (int)time.Value.TimeOfDay.TotalMinutes,
            TargetExe = triggerKind is TriggerKind.Interval or TriggerKind.Daily or TriggerKind.Foreground ? target.Text.Trim() : null,
        };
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
