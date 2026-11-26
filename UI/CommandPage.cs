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
    private readonly ListBox list = new() { Dock = DockStyle.Fill, IntegralHeight = false, AccessibleName = "命令库" };
    private readonly ComboBox servers = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
        AccessibleName = "服务器方案" };
    private readonly TextBox filter = new() { Dock = DockStyle.Fill, AccessibleName = "搜索命令" };
    private readonly TextBox name = new() { Dock = DockStyle.Fill, MaxLength = 100, AccessibleName = "命令名称" };
    private readonly ComboBox driver = new() { Width = 145, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "执行方式" };
    private readonly TextBox target = new() { Width = 240, MaxLength = 1024, AccessibleName = "执行目标" };
    private readonly Label targetLabel = Theme.Label("目标");
    private readonly NumericUpDown timeout = new() { Minimum = 1, Maximum = 600, Value = 30, Width = 60,
        AccessibleName = "超时秒数" };
    private readonly CheckBox allow = new() { Text = "允许本机程序预览和运行此命令", AutoSize = true };
    private readonly CheckBox favorite = new() { Text = "收藏", AutoSize = true };
    private readonly CheckBox live = new() { Text = "实时输出", AutoSize = true, Checked = true };
    private readonly CheckBox pretty = new() { Text = "JSON 换行", AutoSize = true, Checked = true };
    private readonly Timer liveTimer = new() { Interval = 120 };
    private readonly TextBox script = Editor("命令内容");
    private readonly TextBox output = Editor("运行输出");
    private readonly Button execute = Theme.Button("直接执行", primary: true);
    private readonly Button cancelRun = Theme.Button("取消执行");
    private readonly Label hint = Theme.Label("");
    private readonly Label interfaceTarget = Theme.Label("宏窗口未绑定");
    private readonly Label runStatus = Theme.Label("运行输出");
    private readonly CheckBox server = new() { Text = "启用本机 CLI / MCP", AutoSize = true };
    private readonly List<CommandEntry> entries;
    private CommandEntry draft = new();
    private bool loading;
    private bool selectingServer;
    private bool dirty;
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
        output.BackColor = Color.White;
        output.MaxLength = 200000;
        live.Margin = new Padding(18, 4, 0, 0);
        pretty.Margin = new Padding(18, 4, 0, 0);
        liveTimer.Tick += (_, _) => PumpLive();
        hint.ForeColor = interfaceTarget.ForeColor = Theme.Muted;
        targetLabel.Margin = new Padding(6, 5, 5, 0);
        target.Margin = new Padding(0, 2, 6, 0);
        var newCommand = Theme.Button("＋ 新建片段");
        var save = Theme.Button("保存");
        var remove = Theme.Button("删除");
        var preview = Theme.Button("预览");
        var fill = Theme.Button("填入窗口");
        var bind = Theme.Button("绑定上一个窗口");
        var manage = Theme.Button("管理服务器");
        interfaceTarget.Margin = new Padding(2, 6, 0, 0);
        cancelRun.Enabled = false;
        RefreshServers();

        var libraryColumn = Theme.Stack(new Padding(12),
            (Theme.Label("命令库", 12, true), SizeType.AutoSize, 0),
            (Theme.Label("服务器方案"), SizeType.AutoSize, 0),
            (servers, SizeType.AutoSize, 0),
            (Theme.Row(manage), SizeType.AutoSize, 0),
            (Theme.Label("按名称、目标或内容搜索"), SizeType.AutoSize, 0),
            (filter, SizeType.AutoSize, 0), (list, SizeType.Percent, 100),
            (Theme.Row(newCommand), SizeType.AutoSize, 0));
        libraryColumn.BackColor = Color.White;
        var interfaceRow = Theme.Row(server, bind, interfaceTarget);
        server.Margin = new Padding(0, 7, 8, 0);
        var editor = Theme.Stack(new Padding(15, 0, 0, 10),
            (Theme.Label("名称", 10, true), SizeType.AutoSize, 0),
            (name, SizeType.AutoSize, 0),
            (Theme.Row(driver, targetLabel, target, Theme.Label("超时（秒）"), timeout), SizeType.AutoSize, 0),
            (hint, SizeType.AutoSize, 0),
            (Theme.Row(allow, favorite, live, pretty), SizeType.AutoSize, 0),
            (script, SizeType.Percent, 55),
            (Theme.Row(save, remove, preview, fill, execute, cancelRun), SizeType.AutoSize, 0),
            (runStatus, SizeType.AutoSize, 0),
            (output, SizeType.Percent, 45),
            (interfaceRow, SizeType.Absolute, 40));
        var columns = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 205));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        columns.Controls.Add(libraryColumn, 0, 0);
        columns.Controls.Add(editor, 1, 0);
        Controls.Add(columns);

        filter.TextChanged += (_, _) => RefreshList();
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
            liveTimer.Dispose();
        base.Dispose(disposing);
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
            dirty = true;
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
