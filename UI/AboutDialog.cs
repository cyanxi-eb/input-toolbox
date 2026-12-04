using System;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class AboutDialog : Form
{
    internal AboutDialog(string dataDirectory, string quickHotkey)
    {
        Text = "关于输入工具箱";
        ClientSize = new Size(680, 580);
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 10F);
        BackColor = Color.White;
        var body = new TextBox
        {
            Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
            ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9F),
            Text = Describe(dataDirectory), AccessibleName = "关于信息",
        };
        var close = Theme.Button("关闭");
        close.DialogResult = DialogResult.Cancel;
        AcceptButton = CancelButton = close;
        Controls.Add(Theme.Stack(new Padding(18),
            (Theme.Label("输入工具箱 · KeyboardTyper", 16, true), SizeType.AutoSize, 0),
            (Theme.Label($"版本 {VersionText}"), SizeType.AutoSize, 0),
            (Theme.Label($"急停键：Ctrl+Alt+Q（固定，不可修改） · 快速粘贴：{quickHotkey}"), SizeType.AutoSize, 0),
            (Theme.Label("动作分类", 11, true), SizeType.AutoSize, 0),
            (body, SizeType.Percent, 100),
            (Theme.Row(close), SizeType.AutoSize, 0)));
    }

    private static string VersionText =>
        typeof(AboutDialog).Assembly.GetName().Version is Version version
            ? $"{version.Major}.{version.Minor}.{version.Build}"
            : "0.6.0";

    internal static string Describe(string dataDirectory)
    {
        var text = new StringBuilder();
        text.AppendLine($"数据目录：{dataDirectory}");
        text.AppendLine();
        foreach (string category in ActionCatalog.Categories)
        {
            text.AppendLine($"[{category}]");
            foreach (var descriptor in ActionCatalog.Descriptors.Where(item => item.Category == category))
                text.AppendLine($"  {descriptor.Name}：{descriptor.Description}");
            text.AppendLine();
        }
        return text.ToString();
    }
}
