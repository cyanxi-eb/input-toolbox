using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class CommandPreviewDialog : Form
{
    private readonly Dictionary<string, TextBox> values = new(StringComparer.Ordinal);

    internal CommandPreviewDialog(CommandEntry item, bool fill)
    {
        Text = "命令预览 · " + item.Name;
        ClientSize = new Size(680, 445);
        MinimumSize = new Size(540, 350);
        Font = Theme.UiFont(9.5f);
        BackColor = Theme.Surface;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        string[] parameters = item.Parameters;
        var inputs = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true,
            WrapContents = false, FlowDirection = FlowDirection.TopDown };
        foreach (string parameter in parameters)
        {
            var value = new TextBox { Width = 320, MaxLength = 4096, AccessibleName = parameter };
            values.Add(parameter, value);
            var label = Theme.Label(parameter);
            label.Width = 205;
            label.AutoSize = false;
            label.AutoEllipsis = true;
            label.TextAlign = ContentAlignment.MiddleLeft;
            inputs.Controls.Add(Theme.Row(label, value));
        }
        var preview = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = false,
            ScrollBars = ScrollBars.Both, Font = new Font("Consolas", 11),
        };
        var hint = Theme.Label("");
        var copy = Theme.Button("复制预览");
        var send = Theme.Button("仅填入窗口", primary: true);
        send.Visible = fill;
        var close = Theme.Button("关闭");
        close.DialogResult = DialogResult.Cancel;
        CancelButton = close;

        void Render()
        {
            try
            {
                preview.Text = item.Render(values.ToDictionary(pair => pair.Key, pair => pair.Value.Text, StringComparer.Ordinal));
                send.Enabled = preview.Text.Length > 0 && !preview.Text.Any(char.IsControl);
                copy.Enabled = preview.Text.Length > 0;
                hint.Text = fill && !send.Enabled ? "窗口填入仅接受不含控制字符的单行文字。" :
                    "预览按字面替换。填入后由你确认是否执行。";
            }
            catch (FormatException error)
            {
                preview.Clear();
                send.Enabled = copy.Enabled = false;
                hint.Text = error.Message;
            }
        }
        foreach (TextBox value in values.Values)
            value.TextChanged += (_, _) => Render();
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(preview.Text); hint.Text = "预览已复制。"; }
            catch (ExternalException) { hint.Text = "剪贴板暂时不可用。"; }
        };
        send.Click += (_, _) =>
        {
            FillText = preview.Text;
            DialogResult = DialogResult.OK;
        };
        Controls.Add(Theme.Stack(new Padding(14),
            (inputs, SizeType.Absolute, parameters.Length == 0 ? 0 : Math.Min(150, parameters.Length * 33 + 5)),
            (preview, SizeType.Percent, 100),
            (hint, SizeType.AutoSize, 0),
            (Theme.Row(copy, send, close), SizeType.AutoSize, 0)));
        Render();
    }

    internal string? FillText { get; private set; }
}
