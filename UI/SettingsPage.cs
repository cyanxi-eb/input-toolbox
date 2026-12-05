using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class SettingsPage : UserControl
{
    private readonly NumericUpDown stall = Number(10, 600);
    private readonly NumericUpDown maxRuns = Number(1, 16);
    private readonly NumericUpDown history = Number(20, 1000);
    private readonly CheckBox preventSleep = new() { AutoSize = true, Text = "防止系统休眠" };
    private readonly CheckBox screenOn = new() { AutoSize = true, Text = "保持屏幕常亮" };
    private readonly CheckBox autoArm = new() { AutoSize = true, Text = "启动时自动启用触发器" };
    private readonly CheckBox actionLog = new() { AutoSize = true, Text = "写入动作级事件日志" };
    private readonly Label watchdog = Theme.Label("");
    private readonly Label dataLimits = Theme.Label("");
    private readonly TextBox about = ReadOnlyText("关于");
    private readonly TextBox recent = ReadOnlyText("最近事件");
    private readonly Action changed;
    private readonly Action<string> report;

    internal SettingsPage(Action changed, Action<string> report)
    {
        this.changed = changed;
        this.report = report;
        Dock = DockStyle.Fill;
        BackColor = Color.White;
        var categories = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, AccessibleName = "设置分类" };
        categories.Items.AddRange(["运行", "长跑", "输入", "触发", "数据", "关于"]);
        var body = new Panel { Dock = DockStyle.Fill };
        Control[] pages =
        [
            Theme.Stack(new Padding(12), (Theme.Row(Theme.Label("同时运行上限"), maxRuns), SizeType.AutoSize, 0)),
            Theme.Stack(new Padding(12),
                (Theme.Row(preventSleep, screenOn), SizeType.AutoSize, 0),
                (Theme.Label("电源请求只在有宏运行时生效。屏幕常亮需要启用防止系统休眠。"), SizeType.AutoSize, 0)),
            Theme.Stack(new Padding(12),
                (Theme.Row(Theme.Label("输入引擎无响应判定（秒）"), stall), SizeType.AutoSize, 0),
                (watchdog, SizeType.AutoSize, 0),
                (Theme.Label("调度线程另有固定的 2 秒无心跳保护。"), SizeType.AutoSize, 0),
                (Theme.Label("全局急停  Ctrl+Alt+Q"), SizeType.AutoSize, 0)),
            Theme.Stack(new Padding(12),
                (autoArm, SizeType.AutoSize, 0),
                (Theme.Label("下次启动时应用。"), SizeType.AutoSize, 0)),
            Theme.Stack(new Padding(12),
                (Theme.Row(Theme.Label("运行历史上限"), history, actionLog), SizeType.AutoSize, 0),
                (dataLimits, SizeType.AutoSize, 0),
                (recent, SizeType.Percent, 100)),
            Theme.Stack(new Padding(12), (about, SizeType.Percent, 100)),
        ];
        foreach (var page in pages)
            page.Visible = false;
        body.Controls.AddRange(pages);
        categories.SelectedIndexChanged += (_, _) =>
        {
            for (int i = 0; i < pages.Length; i++)
                pages[i].Visible = categories.SelectedIndex == i;
            if (categories.SelectedIndex == 4)
                RefreshRecent();
        };
        categories.SelectedIndex = 0;
        var columns = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        columns.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        columns.Controls.Add(categories, 0, 0);
        columns.Controls.Add(body, 1, 0);

        var save = Theme.Button("保存", true);
        var defaults = Theme.Button("恢复默认");
        var folder = Theme.Button("打开设置目录");
        preventSleep.CheckedChanged += (_, _) => screenOn.Enabled = preventSleep.Checked;
        stall.ValueChanged += (_, _) => UpdateWatchdog();
        defaults.Click += (_, _) => RestoreDefaults();
        folder.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(AppSettings.DataDirectory);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + AppSettings.DataDirectory + "\"") { UseShellExecute = true });
            }
            catch (Exception error) when (MacroLibrary.IsStorageError(error) ||
                error is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                report("无法打开设置目录。");
            }
        };
        save.Click += (_, _) => Apply(new AppSettings
        {
            StallSeconds = (int)stall.Value, MaxConcurrentRuns = (int)maxRuns.Value, HistoryLimit = (int)history.Value,
            PreventSleep = preventSleep.Checked, KeepScreenOn = screenOn.Checked,
            AutoArmTriggers = autoArm.Checked, ActionLog = actionLog.Checked,
        });
        Controls.Add(Theme.Stack(new Padding(12), (columns, SizeType.Percent, 100),
            (Theme.Row(defaults, folder, save), SizeType.AutoSize, 0)));
        LoadValues(AppSettings.Current);
    }

    internal bool RestoreDefaults(bool confirm = true)
    {
        if (confirm && MessageBox.Show(this, "恢复所有设置为默认值并立即保存？", "恢复默认",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return false;
        return Apply(new AppSettings());
    }

    private bool Apply(AppSettings value)
    {
        if (!AppSettings.TryApply(value))
        {
            report("设置未能写入磁盘。");
            return false;
        }
        LoadValues(AppSettings.Current);
        changed();
        RefreshRecent();
        return true;
    }

    private void LoadValues(AppSettings value)
    {
        stall.Value = value.StallSeconds;
        maxRuns.Value = value.MaxConcurrentRuns;
        history.Value = value.HistoryLimit;
        preventSleep.Checked = value.PreventSleep;
        screenOn.Enabled = value.PreventSleep;
        screenOn.Checked = value.KeepScreenOn;
        autoArm.Checked = value.AutoArmTriggers;
        actionLog.Checked = value.ActionLog;
        dataLimits.Text = $"内存事件日志：最近 {RunLog.RecentLimit} 条 · 运行历史：最多 {value.HistoryLimit} 条";
        UpdateWatchdog();
    }

    private void UpdateWatchdog() => watchdog.Text = $"持续无心跳 {(int)stall.Value + 5} 秒时，看门狗会释放引擎持有的输入。";
    internal void RefreshRecent() => recent.Text = string.Join(Environment.NewLine, RunLog.RecentLines.Reverse());
    internal void SetAbout(string dataDirectory, string quickHotkey)
    {
        var assembly = typeof(SettingsPage).Assembly;
        about.Text = $"版本 {assembly.GetName().Version?.ToString(3)}{Environment.NewLine}" +
            $"程序文件更新时间 {File.GetLastWriteTime(assembly.Location):yyyy-MM-dd HH:mm:ss}{Environment.NewLine}" +
            $"设置文件 {AppSettings.SettingsPath}{Environment.NewLine}" +
            $"快捷粘贴 {quickHotkey} · 全局急停 Ctrl+Alt+Q{Environment.NewLine}{Environment.NewLine}" +
            AboutDialog.Describe(dataDirectory);
    }

    private static NumericUpDown Number(int min, int max) => new() { Minimum = min, Maximum = max, Width = 82, Value = min };
    private static TextBox ReadOnlyText(string label) => new()
    {
        Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical,
        Font = new Font("Consolas", 9F), AccessibleName = label,
    };
}
