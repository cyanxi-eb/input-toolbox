using System.Drawing;
using System.Windows.Forms;

namespace KeyboardTyper;

internal static class Theme
{
    internal static readonly Color Background = Color.FromArgb(244, 247, 252);
    internal static readonly Color Text = Color.FromArgb(24, 38, 62);
    internal static readonly Color Muted = Color.FromArgb(77, 94, 121);
    internal static readonly Color Border = Color.FromArgb(220, 228, 240);
    internal static readonly Color Accent = Color.FromArgb(32, 79, 190);
    internal static readonly Color AccentLight = Color.FromArgb(228, 237, 255);

    internal static Label Label(string text, float points = 10, bool bold = false) => new()
    {
        Text = text, AutoSize = true, ForeColor = Text,
        Font = new Font("Segoe UI", points, bold ? FontStyle.Bold : FontStyle.Regular),
        Margin = new Padding(0, 0, 0, 4),
    };

    internal static Button Button(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text, AutoSize = true, MinimumSize = new Size(64, 32),
            FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            BackColor = primary ? Accent : Color.White,
            ForeColor = primary ? Color.White : Text,
            Padding = new Padding(9, 1, 9, 1), Margin = new Padding(0, 0, 8, 0),
            UseVisualStyleBackColor = false,
        };
        button.FlatAppearance.BorderColor = primary ? Accent : Border;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(42, 92, 204) : AccentLight;
        if (primary)
            button.EnabledChanged += (_, _) => button.BackColor = button.Enabled ? Accent : AccentLight;
        return button;
    }

    internal static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = Padding.Empty,
        };
        row.Controls.AddRange(controls);
        return row;
    }

    internal static TableLayoutPanel Stack(Padding padding, params (Control Control, SizeType Sizing, float Height)[] rows)
    {
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = padding, ColumnCount = 1, RowCount = rows.Length,
            Margin = Padding.Empty,
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < rows.Length; i++)
        {
            var (control, sizing, height) = rows[i];
            table.RowStyles.Add(new RowStyle(sizing, height));
            table.Controls.Add(control, 0, i);
        }
        return table;
    }

    internal static Panel Card(Control content)
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(20),
            Margin = new Padding(0, 0, 0, 14),
        };
        panel.Controls.Add(content);
        return panel;
    }
}
