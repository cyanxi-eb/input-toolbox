using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class MacroTimeline : UserControl
{
    private const int Gutter = 105;
    private const int Lane = 56;
    private const int Header = 28;
    private const int MinBlock = 72;
    private const int ResizeHandle = 6;
    private const int MaxRows = 3;
    private const int MaxAxisPixels = int.MaxValue / 4;
    private const double BasePixelsPerMs = 0.25;
    private static readonly string[] LaneNames = ["键盘", "鼠标", "应用", "AI", "控制"];
    private static readonly Color[] TrackColors =
    [
        Color.FromArgb(226, 238, 255), Color.FromArgb(221, 245, 240), Color.FromArgb(252, 236, 214),
        Color.FromArgb(240, 232, 254), Color.FromArgb(232, 237, 246),
    ];
    private static readonly Color[] TrackAccents =
    [
        Color.FromArgb(37, 99, 235), Color.FromArgb(15, 118, 110), Color.FromArgb(180, 83, 9),
        Color.FromArgb(124, 58, 237), Color.FromArgb(71, 85, 105),
    ];
    private static readonly long[] TickSteps = [100, 200, 250, 500, 1000, 2000, 5000, 10000, 20000,
        30000, 60000, 120000, 300000, 600000, 1800000];

    private IReadOnlyList<MacroStep> steps = Array.Empty<MacroStep>();
    private ClockSettings? settings;
    private long[] starts = [];
    private long[] lengths = [];
    private int[] rows = [];
    private readonly int[] rowCounts = new int[LaneNames.Length];
    private readonly int[] overflow = new int[LaneNames.Length];
    private long totalMs;
    private bool hasUnknownDuration;
    private double basePixelsPerMs = BasePixelsPerMs;
    private int contentPx;
    private int zoomPercent = 100;
    private readonly HScrollBar scroll = new() { Dock = DockStyle.Bottom, SmallChange = 24, AccessibleName = "滚动时间轴" };
    private readonly ToolTip tip = new() { AutoPopDelay = 6000, InitialDelay = 400, ReshowDelay = 150 };
    private Point? dragOrigin;
    private int selected = -1;
    private int hovered = -1;
    private int playing = -1;
    private int insert = -1;
    private long lastDragScroll;
    private bool resizing;
    private int resizeIndex = -1;
    private int resizeOriginX;
    private long resizeOriginal;
    private long resizeMs;

    internal MacroTimeline()
    {
        DoubleBuffered = true;
        AllowDrop = true;
        TabStop = true;
        AccessibleName = "宏时间轴";
        BackColor = Theme.Background;
        ResizeRedraw = true;
        Dock = DockStyle.Fill;
        Controls.Add(scroll);
        scroll.ValueChanged += (_, _) => Invalidate();
    }

    internal event Action<int>? Selected;
    internal event Action<int>? EditRequested;
    internal event Action<ActionKind, int>? AddRequested;
    internal event Action<int, int>? MoveRequested;
    internal event Action<int, long>? ResizeRequested;
    internal event Action? ZoomChanged;

    internal double PixelsPerMs => basePixelsPerMs * zoomPercent / 100.0;

    internal int ZoomPercent
    {
        get => zoomPercent;
        set
        {
            int next = value <= 50 ? 50 : value >= 200 ? 200 : 100;
            if (next == zoomPercent)
                return;
            zoomPercent = next;
            Rebuild();
            UpdateScroll();
            Invalidate();
            ZoomChanged?.Invoke();
        }
    }

    internal void ShowSteps(IReadOnlyList<MacroStep> items, int index, string timingUnit, ClockSettings? settings = null)
    {
        steps = items;
        selected = index;
        this.settings = settings;
        Rebuild();
        UpdateScroll();
        Reveal(index);
        Invalidate();
    }

    internal void SetPlaying(int step)
    {
        if (step == playing)
            return;
        playing = step;
        Invalidate();
    }

    private void Rebuild()
    {
        int count = steps.Count;
        starts = new long[count];
        lengths = new long[count];
        rows = new int[count];
        Array.Clear(rowCounts, 0, rowCounts.Length);
        Array.Clear(overflow, 0, overflow.Length);
        var taken = new List<(double Left, double Right)>[LaneNames.Length * MaxRows];
        for (int i = 0; i < taken.Length; i++)
            taken[i] = [];
        totalMs = 0;
        hasUnknownDuration = false;
        for (int i = 0; i < count; i++)
        {
            long estimate = steps[i].EstimateMs(settings);
            hasUnknownDuration |= estimate < 0;
            lengths[i] = Math.Max(0, estimate);
            starts[i] = totalMs;
            totalMs += lengths[i];
        }
        basePixelsPerMs = Math.Min(BasePixelsPerMs, MaxAxisPixels / (2.0 * Math.Max(1, totalMs)));
        contentPx = 0;
        for (int i = 0; i < count; i++)
        {
            int track = Track(steps[i].Kind);
            double left = starts[i] * PixelsPerMs;
            double width = Math.Max(MinBlock, lengths[i] * PixelsPerMs);
            contentPx = Math.Max(contentPx, (int)Math.Ceiling(left + width));
            rows[i] = -1;
            for (int row = 0; row < MaxRows; row++)
            {
                var spans = taken[track * MaxRows + row];
                bool fits = true;
                foreach (var (spanLeft, spanRight) in spans)
                    if (left < spanRight && spanLeft < left + width)
                    {
                        fits = false;
                        break;
                    }
                if (!fits)
                    continue;
                spans.Add((left, left + width));
                rows[i] = row;
                rowCounts[track] = Math.Max(rowCounts[track], row + 1);
                break;
            }
            if (rows[i] < 0)
                overflow[track]++;
        }
    }

    private int ContentWidth => Gutter + contentPx + 24;
    private int MaxScroll => Math.Max(0, ContentWidth - Math.Max(Gutter + 24, Width));

    private void UpdateScroll()
    {
        int viewport = Math.Max(Gutter + 24, Width);
        scroll.LargeChange = Math.Max(1, viewport - Gutter);
        scroll.Maximum = MaxScroll + scroll.LargeChange - 1;
        scroll.Value = Math.Min(Math.Max(0, scroll.Value), MaxScroll);
        scroll.Enabled = MaxScroll > 0;
    }

    private void Reveal(int index)
    {
        if (index < 0 || index >= steps.Count)
            return;
        int startPx = (int)Math.Round(starts[index] * PixelsPerMs);
        int width = Math.Max(MinBlock, (int)Math.Round(lengths[index] * PixelsPerMs));
        int view = Math.Max(1, Width - Gutter - 8);
        if (startPx < scroll.Value)
            scroll.Value = Math.Max(0, startPx);
        else if (startPx + width > scroll.Value + view)
            scroll.Value = Math.Min(MaxScroll, startPx + width - view);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (scroll is not null)
            UpdateScroll();
    }

    internal Rectangle StepBounds(int index)
    {
        if (index < 0 || index >= steps.Count || rows[index] < 0)
            return Rectangle.Empty;
        int track = Track(steps[index].Kind);
        int rowsHere = Math.Max(1, rowCounts[track]);
        int height = Math.Max(8, (Lane - 8) / rowsHere);
        int top = Header + track * Lane + 4 + rows[index] * height;
        int left = Gutter + (int)Math.Round(starts[index] * PixelsPerMs) - scroll.Value;
        int width = Math.Max(MinBlock, (int)Math.Round(lengths[index] * PixelsPerMs));
        return new Rectangle(left, top, width, Math.Max(8, height - 2));
    }

    internal (long Start, long End) StepRange(int index) =>
        index >= 0 && index < steps.Count ? (starts[index], starts[index] + lengths[index]) : (0, 0);

    internal int InsertionAtX(int x)
    {
        if (steps.Count == 0)
            return 0;
        double time = (x - Gutter + scroll.Value) / PixelsPerMs;
        double best = double.MaxValue;
        int index = steps.Count;
        for (int i = 0; i < steps.Count; i++)
        {
            double start = starts[i];
            double end = starts[i] + lengths[i];
            if (Math.Abs(start - time) <= best)
            {
                best = Math.Abs(start - time);
                index = i;
            }
            if (Math.Abs(end - time) <= best)
            {
                best = Math.Abs(end - time);
                index = i + 1;
            }
        }
        return Math.Min(steps.Count, Math.Max(0, index));
    }

    private int InsertX(int index)
    {
        long at = index >= steps.Count ? totalMs : starts[Math.Max(0, index)];
        return Gutter + (int)Math.Round(at * PixelsPerMs) - scroll.Value;
    }

    private static int Track(ActionKind kind) => kind switch
    {
        ActionKind.Text or ActionKind.Keys or ActionKind.KeyDown or ActionKind.KeyUp => 0,
        ActionKind.Click or ActionKind.MouseDown or ActionKind.MouseUp or ActionKind.Move or ActionKind.Drag or ActionKind.Wheel => 1,
        ActionKind.Launch => 2,
        ActionKind.Ai => 3,
        _ => 4,
    };

    private static bool Resizable(MacroStep step) =>
        step.Kind is ActionKind.Wait or ActionKind.Move or ActionKind.Drag or ActionKind.Keys or ActionKind.Click;

    private int At(Point point)
    {
        for (int i = 0; i < steps.Count; i++)
        {
            Rectangle bounds = StepBounds(i);
            if (!bounds.IsEmpty && bounds.Contains(point))
                return i;
        }
        return -1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var lines = new Pen(Theme.Border);
        using var marker = new Pen(Theme.Accent, 2);
        using var hoverPen = new Pen(Color.FromArgb(147, 182, 245), 1.5f);
        using var active = new Pen(Theme.Success, 2);
        using var labelFont = new Font(Font.FontFamily, Math.Max(8f, Font.SizeInPoints - 0.8f), FontStyle.Bold);
        using var bold = new Font(Font, FontStyle.Bold);
        using var compactNumber = new Font(Font.FontFamily, 9, FontStyle.Bold, GraphicsUnit.Pixel);
        using var grip = new Pen(Color.FromArgb(90, 0, 0, 0));
        TextRenderer.DrawText(g, "时间 →", Font, new Point(12, 6), Theme.Muted);
        for (int i = 0; i < LaneNames.Length; i++)
        {
            int top = Header + i * Lane;
            using var fill = new SolidBrush(i % 2 == 0 ? Color.White : Theme.Background);
            g.FillRectangle(fill, 0, top, Width, Lane);
            using var accentDot = new SolidBrush(TrackAccents[i]);
            g.FillEllipse(accentDot, 12, top + Lane / 2 - 4, 8, 8);
            TextRenderer.DrawText(g, LaneNames[i], bold, new Point(26, top + Lane / 2 - 9), Theme.Text);
            g.DrawLine(lines, 0, top, Width, top);
        }
        g.DrawLine(lines, 0, Header + LaneNames.Length * Lane, Width, Header + LaneNames.Length * Lane);
        DrawTicks(g, lines);
        string caption = (hasUnknownDuration ? "? = 时长未知（等待窗口或 AI）  ·  " : "") + $"缩放 {zoomPercent}%";
        int captionWidth = Math.Min(Math.Max(0, Width - Gutter), TextRenderer.MeasureText(g, caption, Font).Width + 12);
        var captionBounds = new Rectangle(Width - captionWidth, 0, captionWidth, Header);
        using var headerFill = new SolidBrush(BackColor);
        g.FillRectangle(headerFill, captionBounds);
        TextRenderer.DrawText(g, caption, Font, captionBounds, Theme.Muted,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        for (int i = 0; i < steps.Count; i++)
        {
            Rectangle bounds = StepBounds(i);
            if (bounds.IsEmpty)
                continue;
            var step = steps[i];
            int track = Track(step.Kind);
            using var path = Theme.RoundedRect(bounds, 4);
            using var fill = new SolidBrush(step.Kind == ActionKind.Parallel ? Color.FromArgb(228, 232, 240) : TrackColors[track]);
            g.FillPath(fill, path);
            using var stripe = new SolidBrush(step.Kind == ActionKind.Parallel ? Theme.Muted : TrackAccents[track]);
            g.FillRectangle(stripe, bounds.Left + 1, bounds.Top + 2, 3, Math.Max(2, bounds.Height - 4));
            if (Resizable(step))
                g.DrawLine(grip, bounds.Right - 3, bounds.Top + 4, bounds.Right - 3, bounds.Bottom - 4);
            if (i == selected)
                g.DrawPath(marker, path);
            else if (i == hovered)
                g.DrawPath(hoverPen, path);
            if (i == playing)
                g.DrawLine(active, bounds.Left + 2, bounds.Bottom - 2, bounds.Right - 2, bounds.Bottom - 2);
            if (bounds.Height >= 15)
            {
                Rectangle text = new(bounds.Left + 6, bounds.Top, Math.Max(0, bounds.Width - 11), bounds.Height);
                TextRenderer.DrawText(g, BlockLabel(i), labelFont, text, Theme.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
            else
                TextRenderer.DrawText(g, (i + 1).ToString(), compactNumber, bounds, Theme.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        for (int track = 0; track < LaneNames.Length; track++)
            if (overflow[track] > 0)
                TextRenderer.DrawText(g, $"+{overflow[track]}", bold,
                    new Rectangle(Width - 34, Header + track * Lane + 12, 28, 20), Theme.Muted,
                    TextFormatFlags.Right | TextFormatFlags.NoPrefix);
        if (resizing && resizeIndex >= 0 && resizeIndex < steps.Count)
        {
            Rectangle bounds = StepBounds(resizeIndex);
            if (!bounds.IsEmpty)
            {
                int width = (int)Math.Min(MaxAxisPixels, Math.Max(MinBlock, Math.Round(resizeMs * PixelsPerMs)));
                using var dash = new Pen(Theme.Accent, 2) { DashStyle = DashStyle.Dash };
                g.DrawRectangle(dash, bounds.Left, bounds.Top, width, bounds.Height);
                TextRenderer.DrawText(g, $"{resizeMs} ms", bold,
                    new Rectangle(bounds.Left + width + 6, bounds.Top, 100, bounds.Height), Theme.Accent,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }
        if (insert >= 0)
        {
            int x = InsertX(insert);
            g.DrawLine(marker, x, Header - 3, x, Height);
        }
        if (steps.Count == 0)
            TextRenderer.DrawText(g, "把动作拖到轨道上，或点击动作菜单添加。", Font,
                new Point(Gutter + 14, Header + Lane * 2 + 12), Theme.Muted);
    }

    private void DrawTicks(Graphics g, Pen lines)
    {
        long interval = TickInterval();
        double pixels = interval * PixelsPerMs;
        for (long at = (long)(Math.Floor(scroll.Value / pixels) * interval); ; at += interval)
        {
            int x = Gutter + (int)Math.Round(at * PixelsPerMs) - scroll.Value;
            if (x > Width)
                break;
            if (x < Gutter)
                continue;
            g.DrawLine(lines, x, Header, x, Height);
            TextRenderer.DrawText(g, FormatTime(at), Font, new Rectangle(x + 4, 5, 70, Header - 6), Theme.Muted,
                TextFormatFlags.NoPrefix);
        }
    }

    private long TickInterval()
    {
        foreach (long step in TickSteps)
            if (step * PixelsPerMs >= 64)
                return step;
        long interval = TickSteps[TickSteps.Length - 1];
        while (interval * PixelsPerMs < 64)
            interval *= 10;
        return interval;
    }

    private string BlockLabel(int index)
    {
        var step = steps[index];
        int n = index + 1;
        long estimate = step.EstimateMs(settings);
        string timing = estimate < 0 || step.DurationUncertain ? "?" : FormatDuration(lengths[index]);
        return step.Kind switch
        {
            ActionKind.Wait => $"{n}. {timing}",
            ActionKind.Keys => $"{n}. {new Hotkey(step.Modifiers, step.Key)}",
            ActionKind.KeyDown => $"{n}. ↓{Hotkey.KeyName(step.Key)}",
            ActionKind.KeyUp => $"{n}. ↑{Hotkey.KeyName(step.Key)}",
            ActionKind.Text => $"{n}. {(string.IsNullOrEmpty(step.Variable) ? "文字" : "$" + step.Variable)}",
            ActionKind.Click => $"{n}. {MacroStep.ButtonName(step.Button)}",
            ActionKind.MouseDown => $"{n}. ↓{MacroStep.ButtonName(step.Button)}",
            ActionKind.MouseUp => $"{n}. ↑{MacroStep.ButtonName(step.Button)}",
            ActionKind.Move => $"{n}. 移({step.X},{step.Y})",
            ActionKind.Drag => $"{n}. 拖拽 {timing}",
            ActionKind.Wheel => $"{n}. 滚轮 {step.Delta / 120:+#;-#}",
            ActionKind.Launch => $"{n}. {System.IO.Path.GetFileName(step.Executable)}",
            ActionKind.Ai => $"{n}. AI→{step.Variable}",
            ActionKind.LoopStart => $"{n}. 循环×{step.Repetitions}",
            ActionKind.LoopEnd => $"{n}. 循环结束",
            ActionKind.Parallel => $"{n}. 并行 {step.Lanes?.Count ?? 0}轨",
            _ => $"{n}. {step.TypeName} · {timing}",
        };
    }

    private static string FormatDuration(long milliseconds) => milliseconds <= 0 ? "0" :
        milliseconds < 1000 ? $"{milliseconds}ms" : $"{milliseconds / 1000.0:0.##}s";

    private static string FormatTime(long milliseconds) => milliseconds == 0 ? "0" :
        milliseconds % 1000 == 0 ? $"{milliseconds / 1000}s" :
        milliseconds < 1000 ? $"{milliseconds}ms" : $"{milliseconds / 1000.0:0.##}s";

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        int index = At(e.Location);
        if (e.Button == MouseButtons.Right)
        {
            Focus();
            Selected?.Invoke(index);
            return;
        }
        if (index < 0 || e.Button != MouseButtons.Left)
            return;
        Focus();
        Selected?.Invoke(index);
        Rectangle bounds = StepBounds(index);
        if (Resizable(steps[index]) && e.X >= bounds.Right - ResizeHandle)
        {
            resizing = true;
            resizeIndex = index;
            resizeOriginal = lengths[index];
            resizeMs = lengths[index];
            resizeOriginX = e.X;
            dragOrigin = null;
            return;
        }
        if (e.Clicks == 2)
            EditRequested?.Invoke(index);
        else
            dragOrigin = e.Location;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (resizing)
        {
            long delta = (long)Math.Round((e.X - resizeOriginX) / PixelsPerMs);
            resizeMs = Math.Max(0, resizeOriginal + delta);
            Invalidate();
            return;
        }
        int hover = At(e.Location);
        bool onResize = hover >= 0 && Resizable(steps[hover]) && e.X >= StepBounds(hover).Right - ResizeHandle;
        Cursor = onResize ? Cursors.SizeWE : hover >= 0 ? Cursors.Hand : Cursors.Default;
        if (hover != hovered)
        {
            hovered = hover;
            if (hovered >= 0 && hovered < steps.Count)
            {
                var step = steps[hovered];
                var (start, end) = StepRange(hovered);
                string durText = step.EstimateMs(settings) < 0 || step.DurationUncertain
                    ? "时长未知"
                    : $"{FormatTime(start)} → {FormatTime(end)} ({FormatDuration(lengths[hovered])})";
                tip.SetToolTip(this, $"第 {hovered + 1} 步 · {step.TypeName}\n{step.Description}\n{durText}");
            }
            else
                tip.SetToolTip(this, null);
            Invalidate();
        }
        if (dragOrigin is Point origin && e.Button == MouseButtons.Left &&
            Math.Abs(e.X - origin.X) + Math.Abs(e.Y - origin.Y) >= 8 && selected >= 0)
        {
            dragOrigin = null;
            DoDragDrop(selected, DragDropEffects.Move);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (hovered != -1)
        {
            hovered = -1;
            Cursor = Cursors.Default;
            Invalidate();
        }
        base.OnMouseLeave(e);
    }

    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is
        Keys.Left or Keys.Right or Keys.Home or Keys.End or Keys.Enter || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!e.Alt && !e.Control && steps.Count > 0)
        {
            int next = e.KeyCode switch
            {
                Keys.Left => selected <= 0 ? 0 : selected - 1,
                Keys.Right => selected < 0 ? 0 : Math.Min(steps.Count - 1, selected + 1),
                Keys.Home => 0,
                Keys.End => steps.Count - 1,
                _ => int.MinValue,
            };
            if (next != int.MinValue)
            {
                Selected?.Invoke(next);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Enter && selected >= 0)
            {
                EditRequested?.Invoke(selected);
                e.SuppressKeyPress = true;
            }
        }
        base.OnKeyDown(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            tip.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        dragOrigin = null;
        if (resizing)
        {
            int index = resizeIndex;
            long value = resizeMs;
            resizing = false;
            resizeIndex = -1;
            Invalidate();
            if (index >= 0 && value != resizeOriginal)
                ResizeRequested?.Invoke(index, value);
        }
        base.OnMouseUp(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if ((ModifierKeys & Keys.Control) != 0)
        {
            if (e.Delta > 0)
                ZoomPercent = zoomPercent < 100 ? 100 : 200;
            else if (e.Delta < 0)
                ZoomPercent = zoomPercent > 100 ? 100 : 50;
            return;
        }
        scroll.Value = Math.Min(MaxScroll, Math.Max(0, scroll.Value - Math.Sign(e.Delta) * 60));
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        UpdateDrop(e);
    }

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        UpdateDrop(e);
    }

    private void UpdateDrop(DragEventArgs e)
    {
        bool add = e.Data?.GetDataPresent(typeof(ActionKind)) == true;
        bool move = e.Data?.GetDataPresent(typeof(int)) == true;
        e.Effect = add ? DragDropEffects.Copy : move ? DragDropEffects.Move : DragDropEffects.None;
        if (e.Effect != DragDropEffects.None && Math.Abs((long)Environment.TickCount - lastDragScroll) > 160)
        {
            int x = PointToClient(new Point(e.X, e.Y)).X;
            int direction = x >= Width - 28 ? 1 : x < Gutter ? -1 : 0;
            if (direction != 0)
                scroll.Value = Math.Min(MaxScroll, Math.Max(0, scroll.Value + direction * 40));
            lastDragScroll = Environment.TickCount;
        }
        insert = e.Effect == DragDropEffects.None ? -1 : Insertion(e);
        Invalidate();
    }

    protected override void OnDragLeave(EventArgs e)
    {
        insert = -1;
        Invalidate();
        base.OnDragLeave(e);
    }

    private int Insertion(DragEventArgs e)
    {
        Point point = PointToClient(new Point(e.X, e.Y));
        int hit = point.X >= Gutter ? At(point) : -1;
        if (hit >= 0 && (lengths[hit] == 0 || (hit > 0 && starts[hit - 1] == starts[hit])))
        {
            Rectangle block = StepBounds(hit);
            return point.X < block.Left + block.Width / 2 ? hit : hit + 1;
        }
        return InsertionAtX(point.X);
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        insert = -1;
        Invalidate();
        int index = Insertion(e);
        if (e.Data?.GetData(typeof(ActionKind)) is ActionKind kind)
            AddRequested?.Invoke(kind, index);
        else if (e.Data?.GetData(typeof(int)) is int from)
            MoveRequested?.Invoke(from, index > from ? index - 1 : index);
        base.OnDragDrop(e);
    }
}
