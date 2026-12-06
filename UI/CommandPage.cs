using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class CommandPage : UserControl
{
    private readonly CommandLibrary storage;
    private readonly ServerLibrary serverStorage;
    private readonly List<ServerProfile> serverList;
    private readonly ListBox list = new()
    {
        Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None,
        BackColor = Theme.Surface, AccessibleName = "命令库",
    };
    private readonly ComboBox servers = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
        AccessibleName = "服务器方案" };
    private readonly TextBox filter = new() { Dock = DockStyle.Fill, AccessibleName = "搜索命令" };
    private readonly Button clearFilter = new()
    {
        Text = "×", Width = 24, Height = 24, FlatStyle = FlatStyle.Flat, Visible = false,
        BackColor = Theme.SurfaceSubtle, ForeColor = Theme.Muted, Cursor = Cursors.Hand,
        Margin = new Padding(4, 0, 0, 0), AccessibleName = "清空搜索", TabStop = false,
    };
    private readonly TextBox name = new()
    {
        Dock = DockStyle.Fill, MaxLength = 100, AccessibleName = "命令名称",
        Font = Theme.UiFont(10.5f, bold: true),
    };
    private readonly Label stateBadge = Theme.Label("", 8.5f, bold: true);
    private readonly ComboBox driver = new() { Width = 138, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "执行方式" };
    private readonly TextBox target = new() { Width = 220, MaxLength = 1024, AccessibleName = "执行目标" };
    private readonly Label targetLabel = Theme.Label("目标");
    private readonly NumericUpDown timeout = new() { Minimum = 1, Maximum = 600, Value = 30, Width = 64,
        AccessibleName = "超时秒数" };
    private readonly CheckBox allow = new() { Text = "允许本机程序预览和运行此命令", AutoSize = true };
    private readonly CheckBox favorite = new() { Text = "收藏", AutoSize = true };
    private readonly CheckBox live = new() { Text = "实时输出", AutoSize = true, Checked = true };
    private readonly CheckBox pretty = new() { Text = "JSON 换行", AutoSize = true, Checked = true };
    private readonly Timer liveTimer = new() { Interval = 120 };
    private readonly TextBox script = Editor("命令内容");
    private readonly TextBox output = Editor("运行输出");
    private readonly Button execute = Theme.Button("▶ 直接执行", primary: true);
    private readonly Button cancelRun = Theme.Button("取消执行", danger: true);
    private readonly Label hint = Theme.Label("", 8.8f);
    private readonly Label interfaceTarget = Theme.Label("宏窗口未绑定", 8.8f);
    private readonly Label runStatus = Theme.Label("运行输出", 9f, bold: true);
    private readonly CheckBox server = new() { Text = "启用本机 CLI / MCP", AutoSize = true, Cursor = Cursors.Hand };
    private readonly ToolTip tips = new() { AutoPopDelay = 6000, InitialDelay = 450, ReshowDelay = 200 };
    private readonly List<CommandEntry> entries;
    private CommandEntry draft = new();
    private bool loading;
    private bool selectingServer;
    private bool dirty;
    private int hoveredItem = -1;
    private int liveShown;
    private bool liveNote;
    private string pendingCarriageReturn = "";
    private WorkbenchRun? displayedRun;

    internal event Action<string>? Report;
    internal event Action<string, string>? FillRequested;
    internal event Action<CommandEntry>? RunRequested;
    internal event Action<bool>? InterfaceRequested;
    internal event Action? BindRequested;
    internal IReadOnlyList<CommandEntry> Saved => entries;
    internal IReadOnlyList<ServerProfile> SavedServers => serverList;
    internal bool LoadFailed => storage.ReadFailed || serverStorage.ReadFailed;

    internal CommandPage(CommandLibrary? library = null, ServerLibrary? serverLibrary = null)
    {
        storage = library ?? new CommandLibrary();
        serverStorage = serverLibrary ?? new ServerLibrary();
        entries = storage.Load();
        serverList = serverStorage.Load();
        Dock = DockStyle.Fill;
        foreach (CommandDriver type in Enum.GetValues(typeof(CommandDriver)))
            driver.Items.Add(type switch
            {
                CommandDriver.FillOnly => "仅填入",
                CommandDriver.PowerShell7 => "PowerShell 7",
                CommandDriver.Cmd => "CMD",
                CommandDriver.Wsl => "WSL",
                CommandDriver.Ssh => "SSH",
                CommandDriver.SqlServer => "SQL Server",
                _ => type.ToString(),
            });
        output.ReadOnly = true;
        output.BackColor = Theme.SurfaceSubtle;
        output.MaxLength = 200000;
        live.Margin = new Padding(14, 4, 0, 0);
        pretty.Margin = new Padding(14, 4, 0, 0);
        liveTimer.Tick += (_, _) => PumpLive();
        hint.ForeColor = interfaceTarget.ForeColor = Theme.Muted;
        targetLabel.Margin = new Padding(6, 5, 5, 0);
        target.Margin = new Padding(0, 2, 6, 0);
        var newCommand = Theme.Button("＋ 新建片段", subtle: true);
        newCommand.ForeColor = Theme.Accent;
        newCommand.FlatAppearance.BorderColor = Color.FromArgb(186, 209, 250);
        newCommand.Dock = DockStyle.Top;
        newCommand.Margin = new Padding(0, 8, 0, 0);
        var save = Theme.Button("保存");
        var remove = Theme.Button("删除", danger: true);
        var preview = Theme.Button("预览");
        var fill = Theme.Button("填入窗口");
        var bind = Theme.Button("绑定上一个窗口", subtle: true);
        var manage = Theme.Button("管理服务器", subtle: true);
        manage.MinimumSize = new Size(78, 28);
        manage.Margin = Padding.Empty;
        var copyOutput = Theme.Button("复制输出", subtle: true);
        copyOutput.MinimumSize = new Size(68, 24);
        copyOutput.Font = Theme.UiFont(8.5f);
        copyOutput.Padding = new Padding(6, 0, 6, 0);
        var clearOutput = Theme.Button("清空", subtle: true);
        clearOutput.MinimumSize = new Size(48, 24);
        clearOutput.Font = Theme.UiFont(8.5f);
        clearOutput.Padding = new Padding(6, 0, 6, 0);
        clearOutput.Margin = Padding.Empty;
        copyOutput.Click += (_, _) =>
        {
            if (output.TextLength > 0)
            {
                try { Clipboard.SetText(output.Text); Report?.Invoke("运行输出已复制到剪贴板。"); }
                catch (System.Runtime.InteropServices.ExternalException) { Report?.Invoke("剪贴板暂时不可用。"); }
            }
        };
        clearOutput.Click += (_, _) => output.Clear();

        interfaceTarget.Margin = new Padding(4, 6, 0, 0);
        cancelRun.Enabled = false;
        RefreshServers();

        // Sidebar: server scope + search + owner-drawn command list
        Theme.SetCueBanner(filter, "搜索名称、目标或内容...");
        Theme.SetCueBanner(name, "输入命令名称...");
        clearFilter.FlatAppearance.BorderColor = Theme.Border;
        clearFilter.Click += (_, _) => { filter.Clear(); filter.Focus(); };
        var searchRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 6),
        };
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        searchRow.Controls.Add(filter, 0, 0);
        searchRow.Controls.Add(clearFilter, 1, 0);

        list.DrawMode = DrawMode.OwnerDrawFixed;
        list.ItemHeight = 42;
        list.DrawItem += DrawCommandItem;
        list.MouseMove += (_, e) =>
        {
            int idx = list.IndexFromPoint(e.Location);
            if (idx != hoveredItem)
            {
                hoveredItem = idx;
                list.Invalidate();
            }
        };
        list.MouseLeave += (_, _) =>
        {
            if (hoveredItem != -1) { hoveredItem = -1; list.Invalidate(); }
        };

        var serverLabel = Theme.Label("服务器方案", 9f, bold: true);
        serverLabel.ForeColor = Theme.Muted;
        var serverRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 8),
        };
        serverRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        serverRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        servers.Margin = new Padding(0, 1, 6, 0);
        serverRow.Controls.Add(servers, 0, 0);
        serverRow.Controls.Add(manage, 1, 0);

        var cmdHeader = Theme.Label("命令库", 9f, bold: true);
        cmdHeader.ForeColor = Theme.Muted;
        var libraryInner = Theme.Stack(new Padding(12),
            (serverLabel, SizeType.AutoSize, 0),
            (serverRow, SizeType.AutoSize, 0),
            (cmdHeader, SizeType.AutoSize, 0),
            (searchRow, SizeType.AutoSize, 0),
            (list, SizeType.Percent, 100),
            (newCommand, SizeType.AutoSize, 0));
        var libraryColumn = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Margin = Padding.Empty };
        libraryColumn.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawRectangle(pen, 0, 0, libraryColumn.Width - 1, libraryColumn.Height - 1);
        };
        libraryColumn.Controls.Add(libraryInner);

        // Top row of command editor: Name + state badge + primary action buttons
        stateBadge.Padding = new Padding(7, 2, 7, 2);
        stateBadge.Margin = new Padding(8, 5, 4, 0);
        favorite.Margin = new Padding(4, 6, 8, 0);
        cancelRun.Margin = Padding.Empty;
        var topActions = Theme.Row(stateBadge, favorite, save, execute, cancelRun);
        var nameRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 6),
        };
        nameRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        nameRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        nameRow.Controls.Add(name, 0, 0);
        nameRow.Controls.Add(topActions, 1, 0);

        var timeoutLabel = Theme.Label("超时(秒)");
        timeoutLabel.Margin = new Padding(6, 5, 4, 0);
        var secondaryRow = Theme.Row(driver, targetLabel, target, timeoutLabel, timeout, preview, fill, remove);
        secondaryRow.Margin = new Padding(0, 0, 0, 4);
        var flagsRow = Theme.Row(allow, live, pretty);
        flagsRow.Margin = new Padding(0, 0, 0, 4);

        // Draggable splitter between command script and output
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 6,
            BackColor = Theme.Background, Margin = new Padding(0, 2, 0, 4),
            Panel1MinSize = 90, Panel2MinSize = 80,
        };
        split.Panel1.Controls.Add(script);
        var outputHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Top, Height = 28, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty,
        };
        outputHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        outputHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        runStatus.AutoSize = false;
        runStatus.Dock = DockStyle.Fill;
        runStatus.AutoEllipsis = true;
        runStatus.TextAlign = ContentAlignment.MiddleLeft;
        outputHeader.Controls.Add(runStatus, 0, 0);
        outputHeader.Controls.Add(Theme.Row(copyOutput, clearOutput), 1, 0);
        split.Panel2.Controls.Add(output);
        split.Panel2.Controls.Add(outputHeader);
        bool splitPositioned = false;
        split.SizeChanged += (_, _) =>
        {
            if (!splitPositioned && split.Height > 200)
            {
                splitPositioned = true;
                split.SplitterDistance = Math.Max(split.Panel1MinSize, (int)(split.Height * 0.52));
            }
        };

        var interfaceBar = new Panel
        {
            Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = new Padding(10, 5, 10, 4), Margin = Padding.Empty,
        };
        interfaceBar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawRectangle(pen, 0, 0, interfaceBar.Width - 1, interfaceBar.Height - 1);
        };
        server.Margin = new Padding(0, 6, 10, 0);
        interfaceBar.Controls.Add(Theme.Row(server, bind, interfaceTarget));

        var editor = Theme.Stack(new Padding(14, 0, 0, 0),
            (nameRow, SizeType.AutoSize, 0),
            (secondaryRow, SizeType.AutoSize, 0),
            (hint, SizeType.AutoSize, 0),
            (flagsRow, SizeType.AutoSize, 0),
            (split, SizeType.Percent, 100),
            (interfaceBar, SizeType.Absolute, 42));
        var columns = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 254));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        columns.Controls.Add(libraryColumn, 0, 0);
        columns.Controls.Add(editor, 1, 0);
        Controls.Add(columns);

        tips.SetToolTip(save, "保存当前命令 (Ctrl+S)");
        tips.SetToolTip(execute, "直接运行当前命令 (Ctrl+Enter / F5)");
        tips.SetToolTip(cancelRun, "取消正在执行的命令");
        tips.SetToolTip(preview, "填充模板变量并预览最终命令");
        tips.SetToolTip(fill, "将命令填入上一个目标窗口（不会自动按回车）");
        tips.SetToolTip(bind, "将最近一次前台窗口绑定为本机接口宏的目标窗口");

        filter.TextChanged += (_, _) =>
        {
            clearFilter.Visible = filter.TextLength > 0;
            RefreshList();
        };
        servers.SelectedIndexChanged += (_, _) =>
        {
            if (selectingServer)
                return;
            Guid scope = SelectedServerId;
            if (scope != scopeShown)
            {
                if (!ConfirmDiscard())
                {
                    selectingServer = true;
                    int previous = serverList.FindIndex(item => item.Id == scopeShown);
                    servers.SelectedIndex = scopeShown != Guid.Empty && previous >= 0 ? previous + 1 : 0;
                    selectingServer = false;
                    return;
                }
                LoadEntry(entries.Find(entry => entry.ServerId == scope) ?? new CommandEntry
                {
                    ServerId = scope,
                    Driver = scope == Guid.Empty ? CommandDriver.PowerShell7 : CommandDriver.Ssh,
                });
            }
            DescribeDriver();
            RefreshList();
        };
        list.SelectedIndexChanged += (_, _) =>
        {
            if (loading || list.SelectedItem is not CommandEntry selected || selected.Id == draft.Id)
                return;
            if (ConfirmDiscard())
                LoadEntry(selected);
            else
                RefreshList();
        };
        newCommand.Click += (_, _) =>
        {
            if (ConfirmDiscard())
            {
                var fresh = new CommandEntry();
                if (SelectedServerId != Guid.Empty)
                {
                    fresh.ServerId = SelectedServerId;
                    fresh.Driver = CommandDriver.Ssh;
                }
                LoadEntry(fresh);
                name.Focus();
            }
        };
        manage.Click += (_, _) => ManageServers();
        name.TextChanged += (_, _) => MarkDirty();
        script.TextChanged += (_, _) => MarkDirty();
        target.TextChanged += (_, _) => MarkDirty();
        timeout.ValueChanged += (_, _) => MarkDirty();
        allow.CheckedChanged += (_, _) => MarkDirty();
        favorite.CheckedChanged += (_, _) => MarkDirty();
        driver.SelectedIndexChanged += (_, _) => { DescribeDriver(); MarkDirty(); };
        save.Click += (_, _) => Save();
        remove.Click += (_, _) => Remove();
        preview.Click += (_, _) => Prepare(fillWindow: false);
        fill.Click += (_, _) => Prepare(fillWindow: true);
        execute.Click += (_, _) => RunRequested?.Invoke(CaptureEntry());
        cancelRun.Click += (_, _) =>
        {
            displayedRun?.RequestCancel();
            if (displayedRun is WorkbenchRun run)
                DisplayRun(run);
        };
        server.CheckedChanged += (_, _) => InterfaceRequested?.Invoke(server.Checked);
        bind.Click += (_, _) => BindRequested?.Invoke();
        LoadEntry(entries.FirstOrDefault() ?? new CommandEntry());
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            liveTimer.Dispose();
            tips.Dispose();
        }
        base.Dispose(disposing);
    }

    internal bool HandleEditorKey(Keys keys)
    {
        if (keys == (Keys.Control | Keys.S))
        {
            Save();
            return true;
        }
        if ((keys == (Keys.Control | Keys.Enter) || keys == Keys.F5) && execute.Enabled)
        {
            RunRequested?.Invoke(CaptureEntry());
            return true;
        }
        return false;
    }

    private void DrawCommandItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= list.Items.Count || list.Items[e.Index] is not CommandEntry item)
            return;
        bool isSelected = (e.State & DrawItemState.Selected) != 0;
        bool isHovered = !isSelected && e.Index == hoveredItem;
        using var bg = new SolidBrush(isSelected ? Theme.AccentLight : isHovered ? Theme.SurfaceSubtle : Theme.Surface);
        e.Graphics.FillRectangle(bg, e.Bounds);
        if (isSelected)
        {
            using var bar = new SolidBrush(Theme.Accent);
            e.Graphics.FillRectangle(bar, e.Bounds.Left, e.Bounds.Top + 6, 3, e.Bounds.Height - 12);
        }
        var topRect = new Rectangle(e.Bounds.Left + 10, e.Bounds.Top + 3, e.Bounds.Width - 18, 19);
        var subRect = new Rectangle(e.Bounds.Left + 10, e.Bounds.Top + 22, e.Bounds.Width - 18, 16);
        string title = (item.Favorite ? "★ " : "") + item.Name;
        string sub = item.Driver switch
        {
            CommandDriver.FillOnly => "仅填入",
            CommandDriver.PowerShell7 => "PowerShell 7",
            CommandDriver.Cmd => "CMD",
            CommandDriver.Wsl => string.IsNullOrEmpty(item.Destination) ? "WSL" : $"WSL · {item.Destination}",
            CommandDriver.Ssh => string.IsNullOrEmpty(item.Destination) ? "SSH" : $"SSH · {item.Destination}",
            CommandDriver.SqlServer => string.IsNullOrEmpty(item.Destination) ? "SQL Server" : $"SQL · {item.Destination}",
            _ => string.IsNullOrEmpty(item.Destination) ? item.Driver.ToString() : $"{item.Driver} · {item.Destination}",
        };
        using var nameFont = Theme.UiFont(9.2f, bold: isSelected);
        using var subFont = Theme.UiFont(8f);
        TextRenderer.DrawText(e.Graphics, title, nameFont, topRect, isSelected ? Theme.Accent : Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        TextRenderer.DrawText(e.Graphics, sub, subFont, subRect, Theme.Muted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        using var sep = new Pen(Color.FromArgb(240, 243, 248));
        e.Graphics.DrawLine(sep, e.Bounds.Left + 8, e.Bounds.Bottom - 1, e.Bounds.Right - 8, e.Bounds.Bottom - 1);
    }

    private void UpdateStateBadge()
    {
        bool saved = entries.Any(e => e.Id == draft.Id);
        if (dirty)
        {
            stateBadge.Text = "未保存";
            stateBadge.ForeColor = Theme.Warning;
            stateBadge.BackColor = Theme.WarningLight;
        }
        else if (saved)
        {
            stateBadge.Text = "已保存";
            stateBadge.ForeColor = Theme.Success;
            stateBadge.BackColor = Theme.SuccessLight;
        }
        else
        {
            stateBadge.Text = "新建片段";
            stateBadge.ForeColor = Theme.Muted;
            stateBadge.BackColor = Theme.SurfaceSubtle;
        }
    }

    private static TextBox Editor(string title) => new()
    {
        Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true, AcceptsTab = true, WordWrap = false,
        ScrollBars = ScrollBars.Both, Font = new Font("Consolas", 11), AccessibleName = title,
    };

    private Guid SelectedServerId => servers.SelectedIndex <= 0 ? Guid.Empty : serverList[servers.SelectedIndex - 1].Id;

    // The editor always shows a command belonging to the scope picked above it.
    private Guid scopeShown;

    internal ServerProfile? FindServer(Guid id) => id == Guid.Empty ? null : serverList.Find(item => item.Id == id);

    internal void ApplyImportedData(List<CommandEntry> updatedCommands, List<ServerProfile> updatedServers)
    {
        entries.Clear();
        entries.AddRange(updatedCommands);
        serverList.Clear();
        serverList.AddRange(updatedServers);
        RefreshServers();
        RefreshList();
        DescribeDriver();
    }

    internal void MarkUsed(Guid id)
    {
        var entry = entries.FirstOrDefault(item => item.Id == id);
        if (entry is null)
            return;
        entry.LastUsedUtc = DateTime.UtcNow;
        storage.Save(entries);
        RefreshList();
    }

    private void RefreshServers()
    {
        Guid keep = servers.SelectedIndex >= 0 && servers.SelectedIndex <= serverList.Count ? SelectedServerId : Guid.Empty;
        selectingServer = true;
        servers.BeginUpdate();
        servers.Items.Clear();
        servers.Items.Add("本机 / 通用命令");
        foreach (var profile in serverList)
            servers.Items.Add(profile.ToString());
        int index = serverList.FindIndex(item => item.Id == keep);
        servers.SelectedIndex = keep != Guid.Empty && index >= 0 ? index + 1 : 0;
        servers.EndUpdate();
        selectingServer = false;
    }

    private void ManageServers()
    {
        using var dialog = new ServerDialog(serverStorage, serverList);
        dialog.ShowDialog(this);
        RefreshServers();
        RefreshList();
        DescribeDriver();
        Report?.Invoke("服务器方案已更新。");
    }

    private CommandEntry CaptureEntry()
    {
        Guid scope = SelectedServerId;
        return new CommandEntry
        {
            Id = draft.Id, Name = name.Text.Trim(), Script = script.Text,
            Driver = scope != Guid.Empty ? CommandDriver.Ssh : (CommandDriver)driver.SelectedIndex,
            Destination = scope == Guid.Empty && target.Enabled ? target.Text.Trim() : "",
            TimeoutSeconds = (int)timeout.Value, AllowProgram = allow.Checked, ServerId = scope,
            Favorite = favorite.Checked, LastUsedUtc = draft.LastUsedUtc,
        };
    }

    internal bool ConfirmDiscard() => !dirty || MessageBox.Show(this, "放弃当前未保存的命令修改？", "命令工作台",
        MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    internal void SetBoundWindow(string window) => interfaceTarget.Text = window;

    // Remote output is LF only, and the Win32 edit control drops a lone LF on screen even though copying keeps it.
    private static string DisplayText(string value) =>
        value.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", Environment.NewLine);

    internal void DisplayRun(WorkbenchRun run)
    {
        displayedRun = run;
        cancelRun.Enabled = run.State == "running";
        var result = run.Output;
        runStatus.Text = $"运行输出 · {run.Name} · {StateLabel(run.State)}" +
            (result?.ExitCode is int code ? $" · 退出码 {code}" : "") + (result?.Truncated == true ? " · 已截断" : "");
        if (run.Active && live.Checked)
        {
            liveShown = 0;
            liveNote = false;
            pendingCarriageReturn = "";
            output.Text = "";
            liveTimer.Start();
            PumpLive();
        }
        else
        {
            liveTimer.Stop();
            string text = result is null ? run.Message ?? "" :
                string.Join(Environment.NewLine, new[] { result.Error, result.Stdout,
                    result.Stderr.Length == 0 ? null : "[stderr]" + Environment.NewLine + result.Stderr }
                    .Where(value => !string.IsNullOrEmpty(value)));
            text = DisplayText(text);
            output.Text = pretty.Checked && JsonPretty.TryFormat(text, out var formatted) ? formatted : text;
        }
        UpdateExecuteButton();
    }

    // The pump threads append to the run buffer; the timer copies new text into the output box on the UI thread.
    private void PumpLive()
    {
        if (!live.Checked || IsDisposed || displayedRun is not WorkbenchRun run || !run.Active)
        {
            liveTimer.Stop();
            return;
        }
        string chunk = run.LiveSince(liveShown);
        if (chunk.Length > 0)
        {
            liveShown += chunk.Length;
            string text = pendingCarriageReturn + chunk;
            pendingCarriageReturn = "";
            if (text.EndsWith("\r", StringComparison.Ordinal))
            {
                pendingCarriageReturn = "\r";
                text = text.Substring(0, text.Length - 1);
            }
            output.AppendText(DisplayText(text));
        }
        if (run.LiveTruncated && !liveNote)
        {
            liveNote = true;
            output.AppendText(Environment.NewLine + "…（实时输出已截断，完成后显示完整结果）");
        }
        if (chunk.Length > 0)
        {
            output.SelectionStart = output.TextLength;
            output.ScrollToCaret();
        }
    }

    internal void ObserveRun(WorkbenchRun run)
    {
        if (ReferenceEquals(displayedRun, run) || run.Kind == "command" && run.ProgramVisible && displayedRun?.Active != true)
            DisplayRun(run);
    }

    internal static string StateLabel(string state) => state switch
    {
        "running" => "运行中",
        "cancelling" => "取消中",
        "succeeded" => "已完成",
        "cancelled" => "已取消",
        "timed_out" => "超时",
        _ => "执行失败",
    };

    private void MarkDirty()
    {
        if (!loading)
        {
            dirty = true;
            UpdateStateBadge();
        }
    }

    private void LoadEntry(CommandEntry entry)
    {
        loading = true;
        draft = entry;
        scopeShown = entry.ServerId;
        name.Text = entry.Name;
        script.Text = entry.Script;
        target.Text = entry.Destination;
        timeout.Value = entry.TimeoutSeconds;
        allow.Checked = entry.AllowProgram;
        favorite.Checked = entry.Favorite;
        driver.SelectedIndex = (int)entry.Driver;
        selectingServer = true;
        int index = serverList.FindIndex(item => item.Id == entry.ServerId);
        servers.SelectedIndex = index >= 0 ? index + 1 : 0;
        selectingServer = false;
        DescribeDriver();
        loading = false;
        dirty = false;
        UpdateStateBadge();
        RefreshList();
        if (storage.ReadFailed)
            hint.Text = "命令库读取失败，已保留磁盘上的文件。";
        else if (serverStorage.ReadFailed)
            hint.Text = "服务器方案读取失败，已保留磁盘上的文件。";
    }

    private void DescribeDriver()
    {
        var type = (CommandDriver)driver.SelectedIndex;
        var profile = FindServer(SelectedServerId);
        bool bound = profile is not null;
        driver.Enabled = !bound;
        target.Enabled = !bound && type is CommandDriver.Wsl or CommandDriver.Ssh or CommandDriver.SQLite or
            CommandDriver.PostgreSQL or CommandDriver.SqlServer;
        targetLabel.Visible = target.Visible = target.Enabled;
        hint.Text = bound ? $"通过「{profile!.Name}」({profile.User}@{profile.Host}) 的 SSH 执行，目标栏不使用。" : type switch
        {
            CommandDriver.Wsl => "目标填 WSL 发行版名称，留空使用默认发行版。",
            CommandDriver.Ssh => "目标填 SSH 主机别名，使用 OpenSSH 已配置的非交互登录；或在上方选择服务器方案。",
            CommandDriver.SQLite => "目标填已有的 SQLite 数据库绝对路径，使用 sqlite3.exe。",
            CommandDriver.PostgreSQL => "目标填 psql 数据库名或连接配置，使用客户端凭据。",
            CommandDriver.SqlServer => "目标填 SQL Server 实例，使用 sqlcmd 和 Windows 集成身份。",
            _ => "用 {{变量}} 预览和填入单行片段。直接执行使用固定命令。",
        };
        UpdateExecuteButton();
    }

    private void UpdateExecuteButton() => execute.Enabled = (driver.SelectedIndex > (int)CommandDriver.FillOnly ||
        SelectedServerId != Guid.Empty) && displayedRun?.Active != true;

    private void RefreshList()
    {
        loading = true;
        list.BeginUpdate();
        list.Items.Clear();
        string query = filter.Text.Trim();
        Guid scope = SelectedServerId;
        list.Items.AddRange(entries.Where(entry => entry.ServerId == scope && MatchesFilter(entry, query))
            .OrderByDescending(entry => entry.Favorite).ThenByDescending(entry => entry.LastUsedUtc)
            .ThenBy(entry => entry.Name).ToArray());
        list.SelectedItem = entries.Find(entry => entry.Id == draft.Id);
        list.EndUpdate();
        loading = false;
    }

    internal static bool MatchesFilter(CommandEntry entry, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;
        return entry.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
            entry.Driver.ToString().IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
            entry.Destination.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
            entry.Script.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0;
    }

    private void Save()
    {
        var item = CaptureEntry();
        if (item.Validate() is string error)
        {
            Report?.Invoke(error);
            return;
        }
        var updated = entries.ToList();
        int index = updated.FindIndex(entry => entry.Id == item.Id);
        if (index >= 0)
            updated[index] = item;
        else
            updated.Add(item);
        if (Commit(updated))
        {
            LoadEntry(item);
            Report?.Invoke(FindServer(item.ServerId) is ServerProfile profile
                ? $"命令已保存到「{profile.Name}」。"
                : "命令已保存。");
        }
    }

    private void Remove()
    {
        if (!entries.Any(entry => entry.Id == draft.Id) ||
            MessageBox.Show(this, "删除这个已保存的命令？", "命令工作台", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        if (Commit(entries.Where(entry => entry.Id != draft.Id).ToList()))
            LoadEntry(new CommandEntry());
    }

    private bool Commit(List<CommandEntry> updated)
    {
        if (!storage.Save(updated))
        {
            Report?.Invoke("保存失败，原命令库已保留。");
            return false;
        }
        entries.Clear();
        entries.AddRange(updated);
        return true;
    }

    private void Prepare(bool fillWindow)
    {
        var item = CaptureEntry();
        if (item.Validate() is string invalid)
        {
            Report?.Invoke(invalid);
            return;
        }
        try
        {
            using var dialog = new CommandPreviewDialog(item, fillWindow);
            if (dialog.ShowDialog(this) == DialogResult.OK && dialog.FillText is string text)
                FillRequested?.Invoke(item.Name, text);
        }
        catch (FormatException error)
        {
            Report?.Invoke(error.Message);
        }
    }
}
