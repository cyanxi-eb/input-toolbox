using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class ServerDialog : Form
{
    private readonly ServerLibrary storage;
    private readonly List<ServerProfile> servers;
    private readonly ListBox list = new() { Dock = DockStyle.Fill, IntegralHeight = false, AccessibleName = "服务器列表" };
    private readonly TextBox name = new() { Dock = DockStyle.Fill, MaxLength = 60, AccessibleName = "服务器名称" };
    private readonly TextBox host = new() { Width = 300, MaxLength = 254, AccessibleName = "主机地址" };
    private readonly NumericUpDown port = new() { Minimum = 1, Maximum = 65535, Value = 22, Width = 80 };
    private readonly TextBox user = new() { Dock = DockStyle.Fill, MaxLength = 64, AccessibleName = "登录用户名" };
    private readonly TextBox password = new() { Dock = DockStyle.Fill, MaxLength = 200, UseSystemPasswordChar = true,
        AccessibleName = "登录密码" };
    private readonly TextBox note = new() { Dock = DockStyle.Fill, MaxLength = 300, AccessibleName = "备注" };
    private readonly Label status = Theme.Label("");
    private readonly Button test = Theme.Button("测试连接");
    private ServerProfile draft = new();
    private bool loading;

    internal IReadOnlyList<ServerProfile> Servers => servers;

    internal ServerDialog(ServerLibrary storage, List<ServerProfile> servers)
    {
        this.storage = storage;
        this.servers = servers;
        Text = "服务器方案";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(780, 560);
        MinimumSize = new Size(720, 500);
        status.ForeColor = Theme.Muted;

        var newServer = Theme.Button("＋ 新建服务器");
        var removeServer = Theme.Button("删除");
        var saveServer = Theme.Button("保存", primary: true);
        var close = Theme.Button("关闭");

        var libraries = Theme.Stack(new Padding(14),
            (Theme.Label("服务器", 12, true), SizeType.AutoSize, 0),
            (Theme.Label("每台服务器有独立的命令方案"), SizeType.AutoSize, 0),
            (list, SizeType.Percent, 100),
            (Theme.Row(newServer, removeServer), SizeType.AutoSize, 0));

        var form = Theme.Stack(new Padding(16, 0, 0, 12),
            (Theme.Label("名称", 10, true), SizeType.AutoSize, 0),
            (name, SizeType.AutoSize, 0),
            (Theme.Label("主机地址"), SizeType.AutoSize, 0),
            (Theme.Row(host, Theme.Label("端口"), port), SizeType.AutoSize, 0),
            (Theme.Label("登录用户名"), SizeType.AutoSize, 0),
            (user, SizeType.AutoSize, 0),
            (Theme.Label("登录密码"), SizeType.AutoSize, 0),
            (password, SizeType.AutoSize, 0),
            (Theme.Label("备注"), SizeType.AutoSize, 0),
            (note, SizeType.AutoSize, 0),
            (Theme.Label("密码只保存在本机 %LOCALAPPDATA%\\KeyboardTyper\\servers.v1，用 DPAPI 加密。"),
                SizeType.AutoSize, 0),
            (status, SizeType.AutoSize, 0),
            (Theme.Label(""), SizeType.Percent, 100),
            (Theme.Row(saveServer, test, close), SizeType.AutoSize, 0));

        var columns = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        columns.Controls.Add(libraries, 0, 0);
        columns.Controls.Add(form, 1, 0);
        Controls.Add(columns);

        list.SelectedIndexChanged += (_, _) =>
        {
            if (loading || list.SelectedItem is not ServerProfile selected || selected.Id == draft.Id)
                return;
            LoadServer(selected);
        };
        newServer.Click += (_, _) => NewServer();
        removeServer.Click += (_, _) => RemoveServer();
        saveServer.Click += (_, _) => SaveServer();
        close.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        test.Click += async (_, _) => await TestConnection();
        AcceptButton = saveServer;
        LoadServer(servers.FirstOrDefault() ?? new ServerProfile());
    }

    private void LoadServer(ServerProfile server)
    {
        loading = true;
        draft = server;
        name.Text = server.Name;
        host.Text = server.Host;
        port.Value = Math.Min(65535, Math.Max(1, server.Port));
        user.Text = server.User;
        password.Text = server.Password;
        note.Text = server.Note;
        loading = false;
        RefreshList();
        status.Text = "";
    }

    private void RefreshList()
    {
        loading = true;
        list.BeginUpdate();
        list.Items.Clear();
        list.Items.AddRange(servers.ToArray());
        list.SelectedItem = servers.Find(item => item.Id == draft.Id);
        list.EndUpdate();
        loading = false;
    }

    private ServerProfile Snapshot() => new()
    {
        Id = draft.Id, Name = name.Text.Trim(), Host = host.Text.Trim(), Port = (int)port.Value,
        User = user.Text.Trim(), Password = password.Text, Note = note.Text.Trim(),
    };

    private void NewServer()
    {
        draft = new ServerProfile();
        name.Text = host.Text = user.Text = password.Text = note.Text = "";
        port.Value = 22;
        RefreshList();
        status.Text = "填写后点保存。";
        name.Focus();
    }

    private void SaveServer()
    {
        var item = Snapshot();
        if (item.Validate() is string error)
        {
            status.Text = error;
            return;
        }
        var updated = servers.ToList();
        int index = updated.FindIndex(server => server.Id == item.Id);
        if (index >= 0)
            updated[index] = item;
        else
            updated.Add(item);
        if (!Commit(updated))
            return;
        LoadServer(item);
        status.Text = "已保存。";
    }

    private void RemoveServer()
    {
        if (!servers.Any(server => server.Id == draft.Id) ||
            MessageBox.Show(this, "删除这台服务器？它的命令会保留在库里，但不再显示。", "服务器方案",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        if (Commit(servers.Where(server => server.Id != draft.Id).ToList()))
        {
            LoadServer(servers.FirstOrDefault() ?? new ServerProfile());
            status.Text = "已删除。";
        }
    }

    private bool Commit(List<ServerProfile> updated)
    {
        if (!storage.Save(updated))
        {
            status.Text = "保存失败，原服务器方案已保留。";
            return false;
        }
        servers.Clear();
        servers.AddRange(updated);
        return true;
    }

    private async Task TestConnection()
    {
        var item = Snapshot();
        if (item.Validate() is string error)
        {
            status.Text = error;
            return;
        }
        test.Enabled = false;
        status.Text = "正在连接 " + item.Host + " …";
        try
        {
            var (failure, output) = await Task.Run(() =>
            {
                string result = "";
                string? problem = SshRunner.Probe(item, out result);
                return (problem, result);
            });
            status.Text = (failure ?? "连接成功：" + output).Replace(Environment.NewLine, " ");
        }
        catch (Exception problem) when (problem is not OperationCanceledException)
        {
            status.Text = "测试失败：" + problem.Message;
        }
        finally
        {
            test.Enabled = true;
        }
    }
}
