using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class QuickTextPage : UserControl
{
    private readonly TextBox editor = new()
    {
        Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, Multiline = true,
        AcceptsReturn = true, ScrollBars = ScrollBars.Both, WordWrap = false,
        MaxLength = int.MaxValue, Visible = false, AccessibleName = "要输入的文字",
    };
    private readonly Label hiddenText = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
        Text = "按 Ctrl+V 或点击「粘贴」", ForeColor = Theme.Muted,
    };
    private readonly Button clear = Theme.Button("清除");
    private readonly Button apply = Theme.Button("应用", primary: true);
    private bool targetReady;

    internal readonly ShortcutPicker Shortcut = new();
    internal event Action<string>? StatusChanged;
    internal event Action? ApplyRequested;
    internal string Contents => editor.Text;

    internal QuickTextPage()
    {
        var paste = Theme.Button("粘贴");
        var show = new CheckBox { Text = "显示内容", AutoSize = true, Margin = new Padding(6, 6, 0, 0) };
        var frame = new Panel
        {
            Dock = DockStyle.Fill, Padding = new Padding(12), BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 12, 0, 13), BackColor = Theme.Background,
        };
        editor.BackColor = Theme.Background;
        editor.ForeColor = Theme.Text;
        frame.Controls.AddRange([editor, hiddenText]);

        var hint = Theme.Label("把光标放到目标输入框，切回这里再点击「应用」。");
        hint.ForeColor = Theme.Muted;
        hint.Margin = new Padding(4, 7, 0, 0);
        var content = Theme.Card(Theme.Stack(Padding.Empty,
            (Theme.Row(paste, clear, show), SizeType.AutoSize, 0),
            (frame, SizeType.Percent, 100),
            (Theme.Row(apply, hint), SizeType.AutoSize, 0)));
        Controls.Add(Theme.Stack(Padding.Empty,
            (content, SizeType.Percent, 100), (Shortcut, SizeType.Absolute, ShortcutPicker.CardHeight)));

        show.CheckedChanged += (_, _) =>
        {
            editor.Visible = show.Checked;
            hiddenText.Visible = !show.Checked;
            if (show.Checked)
                editor.Focus();
        };
        editor.TextChanged += (_, _) => RefreshButtons();
        paste.Click += (_, _) => Paste();
        clear.Click += (_, _) =>
        {
            editor.Clear();
            editor.ClearUndo();
            StatusChanged?.Invoke("内容已清除。");
        };
        apply.Click += (_, _) => ApplyRequested?.Invoke();
        RefreshButtons();
    }

    internal void SetTargetReady(bool ready)
    {
        targetReady = ready;
        RefreshButtons();
    }

    internal bool HandlePaste(Keys keyData)
    {
        if (keyData != (Keys.Control | Keys.V) || editor.Focused)
            return false;

        Paste();
        return true;
    }

    private void Paste()
    {
        try
        {
            string text = Clipboard.GetText(TextDataFormat.UnicodeText);
            if (text.Length == 0)
            {
                StatusChanged?.Invoke("剪贴板里没有文字。");
                return;
            }
            editor.Text = text;
            editor.ClearUndo();
            StatusChanged?.Invoke("已粘贴。");
        }
        catch (ExternalException)
        {
            StatusChanged?.Invoke("暂时无法读取剪贴板，请重试。");
        }
    }

    private void RefreshButtons()
    {
        bool hasText = editor.TextLength != 0;
        hiddenText.Text = hasText ? $"内容已隐藏 · 长度 {editor.TextLength}" : "按 Ctrl+V 或点击「粘贴」";
        clear.Enabled = hasText;
        apply.Enabled = hasText && targetReady;
    }
}
