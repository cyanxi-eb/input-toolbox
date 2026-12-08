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
    private readonly CheckBox preventSleep = new() { AutoSize = true, Text = "防止系统休眠（仅在有宏运行时生效）" };
    private readonly CheckBox screenOn = new() { AutoSize = true, Text = "保持屏幕常亮（需启用防止系统休眠）" };
    private readonly CheckBox autoArm = new() { AutoSize = true, Text = "启动时自动启用触发器（下次启动时应用）" };
    private readonly CheckBox actionLog = new() { AutoSize = true, Text = "写入动作级事件日志" };
    private readonly Label watchdog = Theme.Label("", 8.8f);
    private readonly Label dataLimits = Theme.Label("", 8.8f);
    private readonly TextBox about = ReadOnlyText("关于");
    private readonly TextBox recent = ReadOnlyText("最近事件");
    private readonly Action changed;
    private readonly Action<string> report;

    internal SettingsPage(Action changed, Action<string> report)
    {
        this.changed = changed;
        this.report = report;
        Dock = DockStyle.Fill;
        BackColor = Theme.Background;

        var categories = new ListBox
        {
            Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None,
            DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 36, BackColor = Theme.Surface,
            AccessibleName = "设置分类",
        };
        categories.Items.AddRange(["常规与运行", "日志与历史", "关于"]);
        categories.DrawItem += (_, e) =>
        {
            if (e.Index < 0 || e.Index >= categories.Items.Count)
                return;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using var bg = new SolidBrush(sel ? Theme.AccentLight : Theme.Surface);
            e.Graphics.FillRectangle(bg, e.Bounds);
            if (sel)
            {
                using var bar = new SolidBrush(Theme.Accent);
                e.Graphics.FillRectangle(bar, e.Bounds.Left, e.Bounds.Top + 6, 3, e.Bounds.Height - 12);
            }
            using var font = Theme.UiFont(9.5f, bold: sel);
            var rect = new Rectangle(e.Bounds.Left + 14, e.Bounds.Top, e.Bounds.Width - 20, e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, categories.Items[e.Index].ToString(), font, rect,
                sel ? Theme.Accent : Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        };

        var sidebarPanel = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = new Padding(0, 8, 0, 8), Margin = Padding.Empty };
        sidebarPanel.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawRectangle(pen, 0, 0, sidebarPanel.Width - 1, sidebarPanel.Height - 1);
        };
        sidebarPanel.Controls.Add(categories);

        watchdog.ForeColor = Theme.Muted;
        dataLimits.ForeColor = Theme.Muted;
        var fastGuardNote = Theme.Label("调度线程另有固定 2 秒无心跳保护 · 全局急停固定为 Ctrl+Alt+Q", 8.8f);
        fastGuardNote.ForeColor = Theme.Muted;

        Panel SectionCard(string heading, params Control[] rows)
        {
            var stack = new TableLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = rows.Length + 1,
                Margin = Padding.Empty, Padding = Padding.Empty,
            };
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var title = Theme.Label(heading, 10f, bold: true);
            title.Margin = new Padding(0, 0, 0, 8);
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.Controls.Add(title, 0, 0);
            for (int i = 0; i < rows.Length; i++)
            {
                stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                rows[i].Margin = new Padding(0, 0, 0, 6);
                stack.Controls.Add(rows[i], 0, i + 1);
            }
            var card = new Panel
            {
                Dock = DockStyle.Top, AutoSize = true, BackColor = Theme.Surface,
                Padding = new Padding(16, 14, 16, 10), Margin = new Padding(0, 0, 0, 12),
            };
            card.Paint += (_, e) =>
            {
                using var pen = new Pen(Theme.Border);
                e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
            };
            card.Controls.Add(stack);
            return card;
        }

        // Page 0: General & Runtime (all core controls visible on one clean scrollable page!)
        var generalScroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(14, 0, 4, 0) };
        var appearanceRow = Theme.Row();
        foreach (var option in new[] { ThemeMode.Dark, ThemeMode.Light, ThemeMode.System })
        {
            var chosen = option;
            var choice = new RadioButton
            {
                Appearance = Appearance.Button, AutoSize = true, TextAlign = ContentAlignment.MiddleCenter,
                Text = option switch { ThemeMode.Light => "☀  亮色", ThemeMode.System => "◐  跟随系统", _ => "☾  暗色" },
                MinimumSize = new Size(96, 32), Margin = new Padding(0, 0, 6, 0), FlatStyle = FlatStyle.Flat,
                Font = Theme.UiFont(9.2f), Cursor = Cursors.Hand, UseVisualStyleBackColor = false, Tag = option,
                AccessibleName = "外观：" + Theme.ModeName(option),
            };
            choice.CheckedChanged += (_, _) =>
            {
                StyleAppearanceChoice(choice);
                if (choice.Checked && !syncingAppearance && Theme.Mode != chosen)
                    ChangeAppearance(chosen);
            };
            appearanceChoices.Add(choice);
            appearanceRow.Controls.Add(choice);
        }
        appearanceHint.ForeColor = Theme.Muted;
        var cardAppearance = SectionCard("外观", appearanceRow, appearanceHint);
        Theme.Changed += SyncAppearance;
        Disposed += (_, _) => Theme.Changed -= SyncAppearance;
        var cardWatchdog = SectionCard("输入安全与看门狗",
            Theme.Row(Theme.Label("输入引擎无响应判定（秒）"), stall),
            watchdog,
            fastGuardNote);
        var cardPower = SectionCard("长跑电源保护",
            preventSleep,
            screenOn);
        var cardRun = SectionCard("运行与触发",
            Theme.Row(Theme.Label("同时运行宏上限"), maxRuns),
            autoArm);
        // Add in reverse order for DockStyle.Top stacking
        generalScroll.Controls.AddRange([cardWatchdog, cardPower, cardRun, cardAppearance]);

        // Page 1: Logs & History
        var refreshBtn = Theme.Button("刷新日志", subtle: true);
        refreshBtn.MinimumSize = new Size(76, 26);
        refreshBtn.Click += (_, _) => RefreshRecent();
        var copyLogBtn = Theme.Button("复制日志", subtle: true);
        copyLogBtn.MinimumSize = new Size(76, 26);
        copyLogBtn.Click += (_, _) =>
        {
            if (recent.TextLength > 0)
            {
                try { Clipboard.SetText(recent.Text); report("最近事件日志已复制。"); }
                catch (System.Runtime.InteropServices.ExternalException) { }
            }
        };
        var logCard = Theme.Card(Theme.Stack(Padding.Empty,
            (Theme.Label("日志与历史记录", 10f, bold: true), SizeType.AutoSize, 0),
            (Theme.Row(Theme.Label("运行历史上限"), history, actionLog), SizeType.AutoSize, 0),
            (Theme.Row(dataLimits, refreshBtn, copyLogBtn), SizeType.AutoSize, 0),
            (recent, SizeType.Percent, 100)));
        var logPage = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 0, 0, 0) };
        logPage.Controls.Add(logCard);

        // Page 2: About
        var aboutCard = Theme.Card(Theme.Stack(Padding.Empty,
            (Theme.Label("关于输入工具箱", 10f, bold: true), SizeType.AutoSize, 0),
            (about, SizeType.Percent, 100)));
        var aboutPage = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 0, 0, 0) };
        aboutPage.Controls.Add(aboutCard);

        var body = new Panel { Dock = DockStyle.Fill };
        Control[] pages = [generalScroll, logPage, aboutPage];
        foreach (var page in pages)
            page.Visible = false;
        body.Controls.AddRange(pages);
        categories.SelectedIndexChanged += (_, _) =>
        {
            for (int i = 0; i < pages.Length; i++)
                pages[i].Visible = categories.SelectedIndex == i;
            if (categories.SelectedIndex == 1)
                RefreshRecent();
        };
        categories.SelectedIndex = 0;

        var columns = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 168));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        columns.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        columns.Controls.Add(sidebarPanel, 0, 0);
        columns.Controls.Add(body, 1, 0);

        var save = Theme.Button("保存设置", primary: true);
        var defaults = Theme.Button("恢复默认");
        var folder = Theme.Button("打开设置目录", subtle: true);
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
            AutoArmTriggers = autoArm.Checked, ActionLog = actionLog.Checked, Appearance = Theme.Mode,
        });
        var actionsRow = Theme.Row(save, defaults, folder);
        actionsRow.Margin = new Padding(0, 10, 0, 0);
        Controls.Add(Theme.Stack(Padding.Empty,
            (columns, SizeType.Percent, 100),
            (actionsRow, SizeType.AutoSize, 0)));
        LoadValues(AppSettings.Current);
        SyncAppearance();
    }

    private readonly System.Collections.Generic.List<RadioButton> appearanceChoices = [];
    private readonly Label appearanceHint = Theme.Label("", 8.8f);
    private bool syncingAppearance;

    private void SyncAppearance()
    {
        syncingAppearance = true;
        foreach (var choice in appearanceChoices)
        {
            choice.Checked = (ThemeMode)choice.Tag! == Theme.Mode;
            StyleAppearanceChoice(choice);
        }
        syncingAppearance = false;
        appearanceHint.Text = Theme.Mode == ThemeMode.System
            ? $"跟随 Windows 应用配色，当前为{(Theme.IsDark ? "暗色" : "亮色")}。切换立即生效并自动保存。"
            : "切换立即生效并自动保存，无需重启。";
    }

    private static void StyleAppearanceChoice(RadioButton choice)
    {
        choice.BackColor = choice.Checked ? Theme.AccentLight : Theme.SurfaceSubtle;
        choice.ForeColor = choice.Checked ? Theme.Accent : Theme.Text;
        choice.FlatAppearance.BorderColor = choice.Checked ? Theme.Accent : Theme.Border;
        choice.FlatAppearance.CheckedBackColor = Theme.AccentLight;
        choice.FlatAppearance.MouseOverBackColor = Theme.AccentLight;
    }

    internal void ChangeAppearance(ThemeMode value)
    {
        var updated = AppSettings.Current.Clone();
        updated.Appearance = value;
        bool saved = AppSettings.TryApply(updated);
        Theme.SetMode(value);
        report(saved ? $"外观已切换为「{Theme.ModeName(value)}」。" : "外观已切换，但设置未能写入磁盘。");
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

    private void UpdateWatchdog() => watchdog.Text = $"持续无心跳 {(int)stall.Value + 5} 秒时，看门狗会自动释放引擎持有的输入。";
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
        BackColor = Theme.SurfaceSubtle, Font = Theme.MonoFont(9.5f), AccessibleName = label,
    };
}
