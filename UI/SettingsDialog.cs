using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class SettingsDialog : Form
{
    private readonly NumericUpDown stall = Number(10, 600);
    private readonly NumericUpDown maxRuns = Number(1, 16);
    private readonly NumericUpDown drift = Number(5, 300);
    private readonly NumericUpDown history = Number(20, 1000);
    private readonly CheckBox preventSleep = new() { AutoSize = true, Text = "防止系统休眠" };
    private readonly CheckBox screenOn = new() { AutoSize = true, Text = "保持屏幕常亮" };
    private readonly CheckBox autoArm = new() { AutoSize = true, Text = "启动时自动启用触发器" };
    private readonly CheckBox actionLog = new() { AutoSize = true, Text = "写入动作级事件日志" };
    private readonly TextBox recent = new() { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
        ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9F) };
    private readonly Action changed;

    internal SettingsDialog(Action changed)
    {
        this.changed = changed;
        Text = "设置";
        ClientSize = new Size(720, 560);
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 10F);
        BackColor = Color.White;
        var settings = AppSettings.Current;
        stall.Value = settings.StallSeconds;
        maxRuns.Value = settings.MaxConcurrentRuns;
        drift.Value = settings.DriftCheckSeconds;
        history.Value = settings.HistoryLimit;
        preventSleep.Checked = settings.PreventSleep;
        screenOn.Checked = settings.KeepScreenOn;
        autoArm.Checked = settings.AutoArmTriggers;
        actionLog.Checked = settings.ActionLog;
        screenOn.Enabled = preventSleep.Checked;
        preventSleep.CheckedChanged += (_, _) => screenOn.Enabled = preventSleep.Checked;

        var save = Theme.Button("保存", true);
        var defaults = Theme.Button("恢复默认");
        var folder = Theme.Button("打开设置目录");
        var close = Theme.Button("关闭");
        close.DialogResult = DialogResult.Cancel;
        save.Click += (_, _) => Save();
        defaults.Click += (_, _) =>
        {
            var value = new AppSettings();
            stall.Value = value.StallSeconds; maxRuns.Value = value.MaxConcurrentRuns;
            drift.Value = value.DriftCheckSeconds; history.Value = value.HistoryLimit;
            preventSleep.Checked = value.PreventSleep; screenOn.Checked = value.KeepScreenOn;
            autoArm.Checked = value.AutoArmTriggers; actionLog.Checked = value.ActionLog;
        };
        folder.Click += (_, _) =>
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe",
                    "/select,\"" + AppSettings.SettingsPath + "\"") { UseShellExecute = true });
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        };
        AcceptButton = save;
        CancelButton = close;
        recent.Text = string.Join(Environment.NewLine, RunLog.RecentLines.Reverse());
        Controls.Add(Theme.Stack(new Padding(18),
            (Theme.Label("运行", 12, true), SizeType.AutoSize, 0),
            (Theme.Row(Theme.Label("卡死判定（秒）"), stall, Theme.Label("同时运行上限"), maxRuns,
                Theme.Label("时间矫正间隔（秒）"), drift), SizeType.AutoSize, 0),
            (Theme.Label("长跑", 12, true), SizeType.AutoSize, 0),
            (Theme.Row(preventSleep, screenOn), SizeType.AutoSize, 0),
            (Theme.Label("触发与数据", 12, true), SizeType.AutoSize, 0),
            (Theme.Row(autoArm, actionLog, Theme.Label("历史上限"), history), SizeType.AutoSize, 0),
            (Theme.Label("急停键　Ctrl+Alt+Q　（本段不支持修改）"), SizeType.AutoSize, 0),
            (Theme.Label("最近事件（动作级，不含键入内容）", 11, true), SizeType.AutoSize, 0),
            (recent, SizeType.Percent, 100),
            (Theme.Row(defaults, folder, close, save), SizeType.AutoSize, 0)));
    }

    private static NumericUpDown Number(int min, int max) => new()
    {
        Minimum = min, Maximum = max, Width = 82, Value = min, AccessibleRole = AccessibleRole.SpinButton,
    };

    private void Save()
    {
        var settings = AppSettings.Current;
        settings.StallSeconds = (int)stall.Value;
        settings.MaxConcurrentRuns = (int)maxRuns.Value;
        settings.DriftCheckSeconds = (int)drift.Value;
        settings.HistoryLimit = (int)history.Value;
        settings.PreventSleep = preventSleep.Checked;
        settings.KeepScreenOn = screenOn.Checked;
        settings.AutoArmTriggers = autoArm.Checked;
        settings.ActionLog = actionLog.Checked;
        settings.Save();
        RunLog.Write("SettingsChanged", "本机设置已修改");
        changed();
        recent.Text = string.Join(Environment.NewLine, RunLog.RecentLines.Reverse());
        DialogResult = DialogResult.OK;
    }
}
