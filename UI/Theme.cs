using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KeyboardTyper;

internal static class Theme
{
    private const int EmSetCueBanner = 0x1501;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    internal static readonly string FontName = ResolveFontName();
    internal static readonly Color Background = Color.FromArgb(244, 246, 250);
    internal static readonly Color Surface = Color.White;
    internal static readonly Color SurfaceSubtle = Color.FromArgb(248, 250, 252);
    internal static readonly Color Text = Color.FromArgb(24, 34, 52);
    internal static readonly Color Muted = Color.FromArgb(92, 107, 130);
    internal static readonly Color Border = Color.FromArgb(218, 226, 238);
    internal static readonly Color BorderStrong = Color.FromArgb(192, 204, 222);
    internal static readonly Color Accent = Color.FromArgb(37, 99, 235);
    internal static readonly Color AccentHover = Color.FromArgb(29, 78, 216);
    internal static readonly Color AccentLight = Color.FromArgb(232, 241, 255);
    internal static readonly Color Success = Color.FromArgb(15, 118, 110);
    internal static readonly Color SuccessLight = Color.FromArgb(230, 247, 244);
    internal static readonly Color Warning = Color.FromArgb(180, 83, 9);
    internal static readonly Color WarningLight = Color.FromArgb(254, 246, 228);
    internal static readonly Color Danger = Color.FromArgb(205, 43, 49);
    internal static readonly Color DangerLight = Color.FromArgb(254, 236, 236);

    private static string ResolveFontName()
    {
        try
        {
            if (FontFamily.Families.Any(f => string.Equals(f.Name, "Microsoft YaHei UI", StringComparison.OrdinalIgnoreCase)))
                return "Microsoft YaHei UI";
        }
        catch { }
        return "Segoe UI";
    }

    internal static Font UiFont(float points = 9.5f, bool bold = false) =>
        new(FontName, points, bold ? FontStyle.Bold : FontStyle.Regular);

    internal static Font MonoFont(float points = 10f) => new("Consolas", points);

    internal static Label Label(string text, float points = 9.5f, bool bold = false) => new()
    {
        Text = text, AutoSize = true, ForeColor = Text,
        Font = UiFont(points, bold),
        Margin = new Padding(0, 0, 0, 4),
    };

    internal static Button Button(string text, bool primary = false, bool danger = false, bool subtle = false)
    {
        Color back = primary ? Accent : danger ? DangerLight : subtle ? SurfaceSubtle : Surface;
        Color fore = primary ? Color.White : danger ? Danger : Text;
        Color border = primary ? Accent : danger ? Color.FromArgb(244, 185, 187) : Border;
        Color hover = primary ? AccentHover : danger ? Color.FromArgb(252, 218, 218) : AccentLight;
        var button = new Button
        {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(56, 30),
            FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            Font = UiFont(9.2f, bold: primary),
            BackColor = back,
            ForeColor = fore,
            Padding = new Padding(10, 1, 10, 1), Margin = new Padding(0, 0, 6, 0),
            UseVisualStyleBackColor = false,
        };
        button.FlatAppearance.BorderColor = border;
        button.FlatAppearance.MouseOverBackColor = hover;
        button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(24, 65, 185) : Color.FromArgb(216, 231, 255);
        button.EnabledChanged += (_, _) =>
        {
            if (primary)
            {
                button.BackColor = button.Enabled ? Accent : Color.FromArgb(176, 198, 240);
                button.FlatAppearance.BorderColor = button.BackColor;
            }
            else if (danger)
            {
                button.BackColor = button.Enabled ? DangerLight : SurfaceSubtle;
                button.ForeColor = button.Enabled ? Danger : Color.FromArgb(165, 176, 194);
                button.FlatAppearance.BorderColor = button.Enabled ? Color.FromArgb(244, 185, 187) : Border;
            }
            else
            {
                button.BackColor = button.Enabled ? (subtle ? SurfaceSubtle : Surface) : SurfaceSubtle;
                button.ForeColor = button.Enabled ? Text : Color.FromArgb(165, 176, 194);
            }
        };
        return button;
    }

    internal static void SetCueBanner(TextBox box, string placeholder)
    {
        void Apply()
        {
            if (box.IsHandleCreated && !box.IsDisposed)
                SendMessage(box.Handle, EmSetCueBanner, (IntPtr)1, placeholder);
        }
        box.HandleCreated += (_, _) => Apply();
        Apply();
    }

    internal static Panel Divider(bool horizontal = true) => new()
    {
        Dock = horizontal ? DockStyle.Top : DockStyle.Left,
        Height = horizontal ? 1 : 0,
        Width = horizontal ? 0 : 1,
        BackColor = Border,
        Margin = Padding.Empty,
    };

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

    internal static Panel Card(Control content, Padding? padding = null)
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill, BackColor = Surface, Padding = padding ?? new Padding(16),
            Margin = new Padding(0, 0, 0, 12),
        };
        panel.Paint += (_, e) =>
        {
            using var pen = new Pen(Border);
            e.Graphics.DrawRectangle(pen, 0, 0, panel.Width - 1, panel.Height - 1);
        };
        panel.Controls.Add(content);
        return panel;
    }

    internal static Icon CreateAppIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var bgPath = RoundedRect(new Rectangle(1, 1, 30, 30), 7);
            using var bgBrush = new LinearGradientBrush(new Point(0, 0), new Point(32, 32),
                Color.FromArgb(37, 99, 235), Color.FromArgb(29, 78, 216));
            g.FillPath(bgBrush, bgPath);

            // Stylized keycap outline + lightning/play glyph
            using var keyPen = new Pen(Color.FromArgb(215, 255, 255, 255), 1.8f);
            using var keyPath = RoundedRect(new Rectangle(6, 7, 20, 18), 4);
            g.DrawPath(keyPen, keyPath);

            PointF[] bolt = [new(17.5f, 10.5f), new(12.5f, 16.8f), new(16.2f, 16.8f), new(14.5f, 21.5f), new(19.8f, 15.2f), new(16.1f, 15.2f)];
            using var white = new SolidBrush(Color.White);
            g.FillPolygon(white, bolt);
        }
        IntPtr handle = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(handle);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    internal static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        int d = Math.Max(1, Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height)));
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
