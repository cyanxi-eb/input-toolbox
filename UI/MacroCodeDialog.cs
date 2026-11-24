using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class MacroCodeDialog<T> : Form where T : class
{
    private readonly Func<string, T> parse;
    private readonly TextBox source = new()
    {
        Dock = DockStyle.Fill, Multiline = true, AcceptsTab = true, AcceptsReturn = true, WordWrap = false,
        ScrollBars = ScrollBars.Both, MaxLength = 2_000_000, AccessibleName = "宏 JSON 代码",
        Font = new Font("Consolas", 12F),
    };
    private readonly Label status = Theme.Label("");

    internal MacroCodeDialog(string title, string initial, Func<string, T> parse)
    {
        this.parse = parse;
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(800, 535);
        MinimumSize = new Size(625, 430);
        Font = new Font("Segoe UI", 10F);
        BackColor = Color.White;
        ShowInTaskbar = false;
        source.Text = initial.TrimStart('\uFEFF');

        var open = Theme.Button("导入 JSON");
        var export = Theme.Button("导出 JSON");
        var validate = Theme.Button("验证");
        var apply = Theme.Button("应用代码", primary: true);
        var cancel = Theme.Button("取消");
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        status.Dock = DockStyle.Fill;
        status.ForeColor = Theme.Accent;
        status.AutoEllipsis = true;
        Controls.Add(Theme.Stack(new Padding(18),
            (Theme.Label("代码和导出的文件可直接读取。含敏感文字时请留在本地宏库。"), SizeType.AutoSize, 0),
            (Theme.Row(open, export, validate), SizeType.AutoSize, 0),
            (source, SizeType.Percent, 100),
            (status, SizeType.Absolute, 25),
            (Theme.Row(apply, cancel), SizeType.AutoSize, 0)));

        open.Click += (_, _) => Open();
        export.Click += (_, _) => Export();
        validate.Click += (_, _) => TryRead(out _);
        apply.Click += (_, _) =>
        {
            if (TryRead(out var result))
            {
                Result = result;
                DialogResult = DialogResult.OK;
            }
        };
    }

    internal T? Result { get; private set; }

    private bool TryRead(out T? result)
    {
        try
        {
            result = parse(source.Text);
            status.Text = "代码有效。";
            return true;
        }
        catch (FormatException error)
        {
            result = null;
            status.Text = error.Message;
            return false;
        }
    }

    private void Open()
    {
        using var dialog = new OpenFileDialog { Filter = "宏代码 (*.json)|*.json|所有文件 (*.*)|*.*" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        try
        {
            if (new FileInfo(dialog.FileName).Length > 8_000_000)
            {
                status.Text = "文件超过 8 MB。";
                return;
            }
            string code = File.ReadAllText(dialog.FileName);
            if (code.Length > source.MaxLength)
            {
                status.Text = "代码超出 200 万字符。";
                return;
            }
            source.Text = code;
            TryRead(out _);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            status.Text = "无法读取文件。";
        }
    }

    private void Export()
    {
        if (!TryRead(out _))
            return;
        using var dialog = new SaveFileDialog { Filter = "宏代码 (*.json)|*.json", DefaultExt = "json" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        try
        {
            File.WriteAllText(dialog.FileName, source.Text, new UTF8Encoding(false));
            status.Text = "文件已导出。";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            status.Text = "无法写入文件。";
        }
    }
}
