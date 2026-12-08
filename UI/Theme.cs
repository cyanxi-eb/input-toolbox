using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace KeyboardTyper;

internal enum ThemeMode { Dark = 0, Light = 1, System = 2 }

/// <summary>
/// One complete colour set. Every <see cref="Color"/> field participates in live theme switching:
/// controls holding an old palette colour are remapped to the same slot of the new palette, so all
/// fields inside a palette must have distinct ARGB values (enforced by the checks).
/// </summary>
internal sealed class Palette
{
    internal string Name = "";
    internal bool IsDark;

    internal Color Background, Surface, SurfaceSubtle, Input, Text, Muted, Faint, Border, BorderStrong, Separator;
    internal Color Accent, AccentHover, AccentLight, AccentBorder, AccentPressed, OnAccent, PrimaryPressed, PrimaryDisabled;
    internal Color Success, SuccessLight, SuccessBorder;
    internal Color Warning, WarningLight, WarningBorder;
    internal Color Danger, DangerLight, DangerBorder, DangerHover;
    internal Color DisabledText;
    internal Color Violet, VioletLight, VioletBorder;
    internal Color CardHover, CardLoop, CardHoverBorder, LoopBadge, TimelineStripe, ParallelFill, MouseBody, MouseBodyStroke;

    // Paint-only tables (not part of remapping).
    internal Color[] ActionAccents = [];
    internal Color KeyDownAccent, KeyUpAccent;
    internal Color[] TrackFills = [];
    internal Color[] TrackAccents = [];

    private static readonly FieldInfo[] ColorFields = typeof(Palette)
        .GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
        .Where(field => field.FieldType == typeof(Color) &&
            field.Name is not (nameof(KeyDownAccent) or nameof(KeyUpAccent)))
        .OrderBy(field => field.MetadataToken)
        .ToArray();

    internal IReadOnlyList<(string Slot, Color Value)> Slots =>
        ColorFields.Select(field => (field.Name, (Color)field.GetValue(this)!)).ToArray();

    internal static readonly Palette Light = new()
    {
        Name = "亮色", IsDark = false,
        Background = Color.FromArgb(244, 246, 250),
        Surface = Color.FromArgb(255, 255, 255),
        SurfaceSubtle = Color.FromArgb(248, 250, 252),
        Input = Color.FromArgb(253, 254, 255),
        Text = Color.FromArgb(24, 34, 52),
        Muted = Color.FromArgb(92, 107, 130),
        Faint = Color.FromArgb(156, 168, 186),
        Border = Color.FromArgb(218, 226, 238),
        BorderStrong = Color.FromArgb(192, 204, 222),
        Separator = Color.FromArgb(240, 243, 248),
        Accent = Color.FromArgb(37, 99, 235),
        AccentHover = Color.FromArgb(29, 78, 216),
        AccentLight = Color.FromArgb(232, 241, 255),
        AccentBorder = Color.FromArgb(172, 200, 248),
        AccentPressed = Color.FromArgb(216, 231, 255),
        OnAccent = Color.FromArgb(255, 255, 254),
        PrimaryPressed = Color.FromArgb(24, 65, 185),
        PrimaryDisabled = Color.FromArgb(176, 198, 240),
        Success = Color.FromArgb(15, 118, 110),
        SuccessLight = Color.FromArgb(230, 247, 244),
        SuccessBorder = Color.FromArgb(116, 198, 188),
        Warning = Color.FromArgb(180, 83, 9),
        WarningLight = Color.FromArgb(254, 246, 228),
        WarningBorder = Color.FromArgb(238, 198, 134),
        Danger = Color.FromArgb(205, 43, 49),
        DangerLight = Color.FromArgb(254, 236, 236),
        DangerBorder = Color.FromArgb(244, 185, 187),
        DangerHover = Color.FromArgb(252, 218, 218),
        DisabledText = Color.FromArgb(165, 176, 194),
        Violet = Color.FromArgb(109, 40, 217),
        VioletLight = Color.FromArgb(243, 238, 255),
        VioletBorder = Color.FromArgb(196, 181, 253),
        CardHover = Color.FromArgb(248, 250, 254),
        CardLoop = Color.FromArgb(251, 249, 255),
        CardHoverBorder = Color.FromArgb(147, 182, 245),
        LoopBadge = Color.FromArgb(124, 58, 237),
        TimelineStripe = Color.FromArgb(254, 255, 255),
        ParallelFill = Color.FromArgb(228, 232, 240),
        MouseBody = Color.FromArgb(242, 246, 251),
        MouseBodyStroke = Color.FromArgb(176, 192, 214),
        ActionAccents =
        [
            Color.FromArgb(53, 93, 175), Color.FromArgb(53, 93, 175), Color.FromArgb(16, 113, 105),
            Color.FromArgb(143, 91, 27), Color.FromArgb(34, 100, 127), Color.FromArgb(113, 73, 162),
            Color.FromArgb(113, 73, 162), Color.FromArgb(113, 73, 162),
        ],
        KeyDownAccent = Color.FromArgb(15, 118, 110),
        KeyUpAccent = Color.FromArgb(113, 73, 162),
        TrackFills =
        [
            Color.FromArgb(226, 238, 255), Color.FromArgb(221, 245, 240), Color.FromArgb(252, 236, 214),
            Color.FromArgb(240, 232, 254), Color.FromArgb(232, 237, 246),
        ],
        TrackAccents =
        [
            Color.FromArgb(37, 99, 235), Color.FromArgb(15, 118, 110), Color.FromArgb(180, 83, 9),
            Color.FromArgb(124, 58, 237), Color.FromArgb(71, 85, 105),
        ],
    };

    internal static readonly Palette Dark = new()
    {
        Name = "暗色", IsDark = true,
        Background = Color.FromArgb(17, 19, 24),
        Surface = Color.FromArgb(27, 30, 37),
        SurfaceSubtle = Color.FromArgb(33, 37, 45),
        Input = Color.FromArgb(21, 24, 30),
        Text = Color.FromArgb(225, 230, 238),
        Muted = Color.FromArgb(142, 152, 168),
        Faint = Color.FromArgb(98, 107, 122),
        Border = Color.FromArgb(46, 52, 63),
        BorderStrong = Color.FromArgb(64, 72, 87),
        Separator = Color.FromArgb(36, 40, 49),
        Accent = Color.FromArgb(84, 145, 255),
        AccentHover = Color.FromArgb(110, 163, 255),
        AccentLight = Color.FromArgb(31, 46, 74),
        AccentBorder = Color.FromArgb(56, 88, 144),
        AccentPressed = Color.FromArgb(40, 60, 98),
        OnAccent = Color.FromArgb(254, 254, 255),
        PrimaryPressed = Color.FromArgb(62, 118, 222),
        PrimaryDisabled = Color.FromArgb(44, 60, 92),
        Success = Color.FromArgb(56, 201, 163),
        SuccessLight = Color.FromArgb(22, 50, 47),
        SuccessBorder = Color.FromArgb(35, 106, 92),
        Warning = Color.FromArgb(240, 172, 82),
        WarningLight = Color.FromArgb(55, 42, 23),
        WarningBorder = Color.FromArgb(118, 85, 40),
        Danger = Color.FromArgb(248, 106, 112),
        DangerLight = Color.FromArgb(58, 29, 33),
        DangerBorder = Color.FromArgb(120, 52, 58),
        DangerHover = Color.FromArgb(76, 36, 41),
        DisabledText = Color.FromArgb(84, 92, 106),
        Violet = Color.FromArgb(170, 142, 252),
        VioletLight = Color.FromArgb(42, 35, 68),
        VioletBorder = Color.FromArgb(96, 78, 156),
        CardHover = Color.FromArgb(31, 36, 46),
        CardLoop = Color.FromArgb(30, 29, 44),
        CardHoverBorder = Color.FromArgb(78, 112, 176),
        LoopBadge = Color.FromArgb(178, 148, 255),
        TimelineStripe = Color.FromArgb(23, 26, 32),
        ParallelFill = Color.FromArgb(44, 49, 60),
        MouseBody = Color.FromArgb(35, 40, 50),
        MouseBodyStroke = Color.FromArgb(80, 92, 112),
        ActionAccents =
        [
            Color.FromArgb(108, 160, 255), Color.FromArgb(108, 160, 255), Color.FromArgb(62, 206, 170),
            Color.FromArgb(232, 170, 92), Color.FromArgb(86, 190, 230), Color.FromArgb(180, 150, 255),
            Color.FromArgb(180, 150, 255), Color.FromArgb(180, 150, 255),
        ],
        KeyDownAccent = Color.FromArgb(62, 206, 170),
        KeyUpAccent = Color.FromArgb(180, 150, 255),
        TrackFills =
        [
            Color.FromArgb(30, 45, 74), Color.FromArgb(23, 54, 50), Color.FromArgb(62, 45, 24),
            Color.FromArgb(46, 36, 72), Color.FromArgb(38, 43, 54),
        ],
        TrackAccents =
        [
            Color.FromArgb(108, 160, 255), Color.FromArgb(62, 206, 170), Color.FromArgb(240, 172, 82),
            Color.FromArgb(180, 150, 255), Color.FromArgb(150, 162, 182),
        ],
    };
}

internal static class Theme
{
    private const int EmSetCueBanner = 0x1501;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? subAppName, string? idList);

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr hWnd, IntPtr rect, IntPtr region, uint flags);

    private static Palette palette = Palette.Dark;
    private static ThemeMode mode = ThemeMode.Dark;
    private static bool idleHooked;
    private static readonly HashSet<Form> styledForms = [];

    internal static event Action? Changed;

    internal static Palette Current => palette;
    internal static ThemeMode Mode => mode;
    internal static bool IsDark => palette.IsDark;

    internal static readonly string FontName = ResolveFontName();
    internal static Color Background => palette.Background;
    internal static Color Surface => palette.Surface;
    internal static Color SurfaceSubtle => palette.SurfaceSubtle;
    internal static Color Input => palette.Input;
    internal static Color Text => palette.Text;
    internal static Color Muted => palette.Muted;
    internal static Color Faint => palette.Faint;
    internal static Color Border => palette.Border;
    internal static Color BorderStrong => palette.BorderStrong;
    internal static Color Separator => palette.Separator;
    internal static Color Accent => palette.Accent;
    internal static Color AccentHover => palette.AccentHover;
    internal static Color AccentLight => palette.AccentLight;
    internal static Color AccentBorder => palette.AccentBorder;
    internal static Color AccentPressed => palette.AccentPressed;
    internal static Color OnAccent => palette.OnAccent;
    internal static Color Success => palette.Success;
    internal static Color SuccessLight => palette.SuccessLight;
    internal static Color SuccessBorder => palette.SuccessBorder;
    internal static Color Warning => palette.Warning;
    internal static Color WarningLight => palette.WarningLight;
    internal static Color WarningBorder => palette.WarningBorder;
    internal static Color Danger => palette.Danger;
    internal static Color DangerLight => palette.DangerLight;
    internal static Color DangerBorder => palette.DangerBorder;
    internal static Color DisabledText => palette.DisabledText;
    internal static Color Violet => palette.Violet;
    internal static Color VioletLight => palette.VioletLight;
    internal static Color VioletBorder => palette.VioletBorder;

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

    // ───────────────────────────── Mode handling ─────────────────────────────

    internal static Palette Resolve(ThemeMode value) => value switch
    {
        ThemeMode.Light => Palette.Light,
        ThemeMode.System => SystemPrefersLight() ? Palette.Light : Palette.Dark,
        _ => Palette.Dark,
    };

    internal static string ModeName(ThemeMode value) => value switch
    {
        ThemeMode.Light => "亮色",
        ThemeMode.System => "跟随系统",
        _ => "暗色",
    };

    internal static bool SystemPrefersLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Selects the palette before any window is created.</summary>
    internal static void Initialize(ThemeMode value)
    {
        mode = Enum.IsDefined(typeof(ThemeMode), value) ? value : ThemeMode.Dark;
        palette = Resolve(mode);
        ToolStripManager.Renderer = new ThemedMenuRenderer();
        if (!idleHooked)
        {
            idleHooked = true;
            Application.Idle += (_, _) => SweepOpenForms();
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (mode == ThemeMode.System && e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
                {
                    var open = Application.OpenForms.Cast<Form>().FirstOrDefault();
                    if (open is { IsHandleCreated: true, IsDisposed: false })
                        open.BeginInvoke((Action)(() => SetMode(ThemeMode.System, force: true)));
                }
            };
        }
    }

    /// <summary>Switches the live UI. All open windows are restyled in place.</summary>
    internal static void SetMode(ThemeMode value, bool force = false)
    {
        if (!Enum.IsDefined(typeof(ThemeMode), value))
            value = ThemeMode.Dark;
        var next = Resolve(value);
        bool paletteChanged = !ReferenceEquals(next, palette);
        if (!paletteChanged && value == mode && !force)
            return;
        var previous = palette;
        mode = value;
        palette = next;
        if (paletteChanged)
        {
            var map = BuildMap(previous, next);
            foreach (Form form in Application.OpenForms.Cast<Form>().ToArray())
            {
                Remap(form, map);
                StyleTree(form);
                ApplyTitleBar(form);
                form.Invalidate(true);
                if (form.IsHandleCreated)
                    RedrawWindow(form.Handle, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0004 | 0x0080 | 0x0400);
            }
        }
        Changed?.Invoke();
    }

    internal static Dictionary<int, Color> BuildMap(Palette from, Palette to)
    {
        var map = new Dictionary<int, Color>();
        var source = from.Slots;
        var target = to.Slots;
        for (int i = 0; i < source.Count; i++)
            map[source[i].Value.ToArgb()] = target[i].Value;
        return map;
    }

    private static Color Map(Color value, Dictionary<int, Color> map) =>
        value.IsEmpty || value.A == 0 || value.IsSystemColor ? value :
        map.TryGetValue(value.ToArgb(), out var next) ? next : value;

    internal static void Remap(Control root, Dictionary<int, Color> map)
    {
        // Phase 1: read every colour from the untouched tree. Reading after a parent has changed would make
        // ambient (inherited) colours look like they belong to the new palette and get remapped twice.
        var pending = new List<Action>();
        void Visit(Control control)
        {
            if (IsExplicit(control, BackColorSet))
            {
                var back = control.BackColor;
                var mapped = Map(back, map);
                if (mapped != back)
                    pending.Add(() => control.BackColor = mapped);
            }
            if (IsExplicit(control, ForeColorSet))
            {
                var fore = control.ForeColor;
                var mapped = Map(fore, map);
                if (mapped != fore)
                    pending.Add(() => control.ForeColor = mapped);
            }

            if (control is ButtonBase { FlatStyle: FlatStyle.Flat } button)
            {
                var flat = button.FlatAppearance;
                Color border = Map(flat.BorderColor, map), over = Map(flat.MouseOverBackColor, map),
                    down = Map(flat.MouseDownBackColor, map), check = Map(flat.CheckedBackColor, map);
                pending.Add(() =>
                {
                    flat.BorderColor = border;
                    flat.MouseOverBackColor = over;
                    flat.MouseDownBackColor = down;
                    flat.CheckedBackColor = check;
                });
            }
            if (control is DataGridView grid)
            {
                foreach (DataGridViewRow row in grid.Rows)
                {
                    var style = row.DefaultCellStyle;
                    Color f = Map(style.ForeColor, map), b = Map(style.BackColor, map),
                        sf = Map(style.SelectionForeColor, map), sb = Map(style.SelectionBackColor, map);
                    pending.Add(() =>
                    {
                        style.ForeColor = f;
                        style.BackColor = b;
                        style.SelectionForeColor = sf;
                        style.SelectionBackColor = sb;
                    });
                }
            }
            foreach (Control child in control.Controls)
                Visit(child);
        }
        Visit(root);
        // Phase 2: apply.
        foreach (var apply in pending)
            apply();
    }

    private static readonly MethodInfo? BackColorSet = typeof(Control).GetMethod("ShouldSerializeBackColor",
        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
    private static readonly MethodInfo? ForeColorSet = typeof(Control).GetMethod("ShouldSerializeForeColor",
        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    /// <summary>True when the colour was assigned on this control rather than inherited from its parent.</summary>
    private static bool IsExplicit(Control control, MethodInfo? probe)
    {
        if (probe is null)
            return true;
        try { return (bool)probe.Invoke(control, null)!; }
        catch (TargetInvocationException) { return true; }
    }

    // ───────────────────────────── Native control styling ─────────────────────────────

    /// <summary>Styles a window and everything it will ever contain. Safe to call repeatedly.</summary>
    internal static void ApplyTo(Form form)
    {
        if (!idleHooked)
            Initialize(mode);
        if (styledForms.Add(form))
        {
            form.FormClosed += (_, _) => styledForms.Remove(form);
            form.HandleCreated += (_, _) => ApplyTitleBar(form);
            HookAdditions(form);
        }
        StyleTree(form);
        ApplyTitleBar(form);
    }

    private static void SweepOpenForms()
    {
        if (styledForms.Count == Application.OpenForms.Count)
            return;
        foreach (Form form in Application.OpenForms.Cast<Form>().ToArray())
            if (!styledForms.Contains(form))
                ApplyTo(form);
    }

    private static void HookAdditions(Control control)
    {
        control.ControlAdded += (_, e) =>
        {
            if (e.Control is null)
                return;
            StyleTree(e.Control);
            HookAdditions(e.Control);
        };
        foreach (Control child in control.Controls)
            HookAdditions(child);
    }

    internal static void StyleTree(Control root)
    {
        StyleNative(root);
        foreach (Control child in root.Controls)
            StyleTree(child);
    }

    private static void StyleNative(Control control)
    {
        string scrollTheme = IsDark ? "DarkMode_Explorer" : "Explorer";
        switch (control)
        {
            case Form form:
                if (form.BackColor.IsSystemColor)
                    form.BackColor = Surface;
                if (form.ForeColor.IsSystemColor)
                    form.ForeColor = Text;
                break;
            case TextBoxBase text:
                if (text.BackColor.IsSystemColor)
                    text.BackColor = Input;
                if (text.ForeColor.IsSystemColor)
                    text.ForeColor = Text;
                if (text.BorderStyle == BorderStyle.Fixed3D)
                    text.BorderStyle = BorderStyle.FixedSingle;
                WhenHandle(text, handle => SetWindowTheme(handle, scrollTheme, null));
                break;
            case ComboBox combo:
                if (combo.BackColor.IsSystemColor)
                    combo.BackColor = Input;
                if (combo.ForeColor.IsSystemColor)
                    combo.ForeColor = Text;
                WhenHandle(combo, handle => SetWindowTheme(handle, IsDark ? "DarkMode_CFD" : null, null));
                break;
            case UpDownBase updown:
                if (updown.BackColor.IsSystemColor)
                    updown.BackColor = Input;
                if (updown.ForeColor.IsSystemColor)
                    updown.ForeColor = Text;
                if (updown.BorderStyle == BorderStyle.Fixed3D)
                    updown.BorderStyle = BorderStyle.FixedSingle;
                foreach (Control part in updown.Controls)
                    WhenHandle(part, handle => SetWindowTheme(handle, scrollTheme, null));
                break;
            case ListBox list:
                if (list.BackColor.IsSystemColor)
                    list.BackColor = Surface;
                if (list.ForeColor.IsSystemColor)
                    list.ForeColor = Text;
                WhenHandle(list, handle => SetWindowTheme(handle, scrollTheme, null));
                break;
            case ListView view:
                if (view.BackColor.IsSystemColor)
                    view.BackColor = Surface;
                if (view.ForeColor.IsSystemColor)
                    view.ForeColor = Text;
                WhenHandle(view, handle => SetWindowTheme(handle, scrollTheme, null));
                break;
            case DataGridView grid:
                grid.EnableHeadersVisualStyles = false;
                grid.BorderStyle = BorderStyle.None;
                grid.BackgroundColor = Surface;
                grid.GridColor = Border;
                grid.DefaultCellStyle.BackColor = Surface;
                grid.DefaultCellStyle.ForeColor = Text;
                grid.DefaultCellStyle.SelectionBackColor = AccentLight;
                grid.DefaultCellStyle.SelectionForeColor = Text;
                grid.ColumnHeadersDefaultCellStyle.BackColor = SurfaceSubtle;
                grid.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
                grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = SurfaceSubtle;
                grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
                grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
                WhenHandle(grid, handle => SetWindowTheme(handle, scrollTheme, null));
                break;
            case ScrollBar bar:
                WhenHandle(bar, handle => SetWindowTheme(handle, scrollTheme, null));
                break;
            case ButtonBase button when button.FlatStyle != FlatStyle.Flat && button is Button:
                button.FlatStyle = FlatStyle.Flat;
                button.UseVisualStyleBackColor = false;
                button.BackColor = SurfaceSubtle;
                button.ForeColor = Text;
                button.FlatAppearance.BorderColor = Border;
                button.FlatAppearance.MouseOverBackColor = AccentLight;
                button.FlatAppearance.MouseDownBackColor = AccentPressed;
                break;
            case CheckBox { Appearance: Appearance.Normal } check:
                if (check.ForeColor.IsSystemColor)
                    check.ForeColor = Text;
                WhenHandle(check, handle => SetWindowTheme(handle, IsDark ? "DarkMode_Explorer" : null, null));
                break;
            case RadioButton { Appearance: Appearance.Normal } radio:
                if (radio.ForeColor.IsSystemColor)
                    radio.ForeColor = Text;
                WhenHandle(radio, handle => SetWindowTheme(handle, IsDark ? "DarkMode_Explorer" : null, null));
                break;
            case DateTimePicker picker:
                picker.CalendarMonthBackground = Input;
                picker.CalendarForeColor = Text;
                break;
            case ScrollableControl { AutoScroll: true } scroll:
                WhenHandle(scroll, handle => SetWindowTheme(handle, scrollTheme, null));
                break;
        }
    }

    private static void WhenHandle(Control control, Action<IntPtr> action)
    {
        if (control.IsHandleCreated)
            action(control.Handle);
        else
        {
            void Once(object? sender, EventArgs e)
            {
                control.HandleCreated -= Once;
                action(control.Handle);
            }
            control.HandleCreated += Once;
        }
    }

    private static void ApplyTitleBar(Form form)
    {
        if (!form.IsHandleCreated)
            return;
        int dark = IsDark ? 1 : 0;
        try
        {
            if (DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int)) != 0)
                DwmSetWindowAttribute(form.Handle, 19, ref dark, sizeof(int));
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    // ───────────────────────────── Factories ─────────────────────────────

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
        var button = new Button
        {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(56, 30),
            FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            Font = UiFont(9.2f, bold: primary),
            Padding = new Padding(10, 1, 10, 1), Margin = new Padding(0, 0, 6, 0),
            UseVisualStyleBackColor = false,
        };
        void Paint()
        {
            if (primary)
            {
                button.BackColor = button.Enabled ? Accent : palette.PrimaryDisabled;
                button.ForeColor = OnAccent;
                button.FlatAppearance.BorderColor = button.BackColor;
                button.FlatAppearance.MouseOverBackColor = AccentHover;
                button.FlatAppearance.MouseDownBackColor = palette.PrimaryPressed;
            }
            else if (danger)
            {
                button.BackColor = button.Enabled ? DangerLight : SurfaceSubtle;
                button.ForeColor = button.Enabled ? Danger : DisabledText;
                button.FlatAppearance.BorderColor = button.Enabled ? DangerBorder : Border;
                button.FlatAppearance.MouseOverBackColor = palette.DangerHover;
                button.FlatAppearance.MouseDownBackColor = palette.DangerHover;
            }
            else
            {
                button.BackColor = button.Enabled ? (subtle ? SurfaceSubtle : Surface) : SurfaceSubtle;
                button.ForeColor = button.Enabled ? Text : DisabledText;
                button.FlatAppearance.BorderColor = Border;
                button.FlatAppearance.MouseOverBackColor = AccentLight;
                button.FlatAppearance.MouseDownBackColor = AccentPressed;
            }
        }
        Paint();
        button.EnabledChanged += (_, _) => Paint();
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
        // Vertically centre plain labels against the taller inputs and buttons that share the row.
        foreach (var label in controls.OfType<Label>())
            if (label.Margin == new Padding(0, 0, 0, 4))
                label.Margin = new Padding(0, 5, 6, 0);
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

    /// <summary>Menu renderer that reads the live palette on every paint.</summary>
    private sealed class ThemedMenuRenderer : ToolStripProfessionalRenderer
    {
        internal ThemedMenuRenderer() : base(new ThemedColorTable()) => RoundedEdges = false;

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Text : DisabledText;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item?.Enabled == false ? DisabledText : Muted;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var rect = new Rectangle(e.ImageRectangle.Left - 2, e.ImageRectangle.Top - 2,
                e.ImageRectangle.Width + 4, e.ImageRectangle.Height + 4);
            using var fill = new SolidBrush(AccentLight);
            using var pen = new Pen(Accent, 1.8f);
            e.Graphics.FillRectangle(fill, rect);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int cx = rect.Left + rect.Width / 2, cy = rect.Top + rect.Height / 2;
            e.Graphics.DrawLines(pen, new PointF[] { new(cx - 4, cy), new(cx - 1, cy + 3), new(cx + 4, cy - 3) });
        }
    }

    private sealed class ThemedColorTable : ProfessionalColorTable
    {
        internal ThemedColorTable() => UseSystemColors = false;
        public override Color ToolStripDropDownBackground => Surface;
        public override Color ImageMarginGradientBegin => Surface;
        public override Color ImageMarginGradientMiddle => Surface;
        public override Color ImageMarginGradientEnd => Surface;
        public override Color MenuBorder => BorderStrong;
        public override Color MenuItemBorder => AccentBorder;
        public override Color MenuItemSelected => AccentLight;
        public override Color MenuItemSelectedGradientBegin => AccentLight;
        public override Color MenuItemSelectedGradientEnd => AccentLight;
        public override Color MenuItemPressedGradientBegin => AccentPressed;
        public override Color MenuItemPressedGradientEnd => AccentPressed;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Border;
        public override Color ToolStripBorder => Border;
        public override Color ToolStripGradientBegin => Surface;
        public override Color ToolStripGradientMiddle => Surface;
        public override Color ToolStripGradientEnd => Surface;
        public override Color CheckBackground => AccentLight;
        public override Color CheckSelectedBackground => AccentLight;
        public override Color CheckPressedBackground => AccentPressed;
    }
}
