using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class MacroTimeline : UserControl
{
    private const int Gutter = 105;
    private const int Cell = 116;
    private const int Lane = 44;
    private const int Header = 28;
    private static readonly string[] LaneNames = ["键盘", "鼠标", "应用", "AI", "控制"];
    private static readonly Color[] TrackColors =
    [
        Color.FromArgb(225, 237, 255), Color.FromArgb(223, 246, 241), Color.FromArgb(250, 234, 213),
        Color.FromArgb(239, 230, 253), Color.FromArgb(230, 235, 244),
    ];
    private IReadOnlyList<MacroStep> steps = Array.Empty<MacroStep>();
    private string[] offsets = [];
    private readonly HScrollBar scroll = new() { Dock = DockStyle.Bottom, SmallChange = 1, AccessibleName = "滚动时间轴" };
    private Point? dragOrigin;
    private int selected = -1;
    private int playing = -1;
    private int insert = -1;
    private long lastDragScroll;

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

    private int Columns => Math.Max(1, (Width - Gutter) / Cell);

    internal void ShowSteps(IReadOnlyList<MacroStep> items, int index, string timingUnit, ClockSettings? settings = null)
    {
        steps = items;
        selected = index;
        offsets = new string[steps.Count];
        long milliseconds = 0, units = 0;
        for (int i = 0; i < steps.Count; i++)
        {
            offsets[i] = timingUnit == "ms" ? $"{milliseconds + units} ms" :
                milliseconds == 0 ? $"{units} {timingUnit}" :
                units == 0 ? $"{milliseconds} ms" :
                settings?.Kind == ClockKind.CounterFile ? $"{milliseconds} ms + {units} ticks" :
                $"{milliseconds + units * 1000.0 / (settings?.PerSecond ?? 1000):0.##} ms";
            if (steps[i].Kind == ActionKind.Wait)
            {
                if (steps[i].Unit == TimeUnit.Clock) units += steps[i].Duration;
                else milliseconds += steps[i].Duration;
            }
        }
        UpdateScroll();
        if (selected >= 0 && selected < scroll.Value)
            scroll.Value = selected;
        if (selected >= scroll.Value + Columns)
            scroll.Value = Math.Min(MaxScroll, selected - Columns + 1);
        Invalidate();
    }

    private int MaxScroll => Math.Max(0, steps.Count - Columns + 1);

    internal void SetPlaying(int step)
    {
        if (step == playing)
            return;
        playing = step;
        Invalidate();
    }

    private void UpdateScroll()
    {
        scroll.LargeChange = Columns;
        scroll.Maximum = Math.Max(Columns - 1, steps.Count);
        scroll.Value = Math.Min(scroll.Value, MaxScroll);
        scroll.Enabled = MaxScroll > 0;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (scroll is not null)
            UpdateScroll();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        using var lines = new Pen(Theme.Border);
        using var marker = new Pen(Theme.Accent, 2);
        using var active = new Pen(Color.FromArgb(20, 113, 92), 2);
        using var bold = new Font(Font, FontStyle.Bold);
        TextRenderer.DrawText(g, "累计等待 →", Font, new Point(10, 7), Theme.Muted);
        for (int i = 0; i < LaneNames.Length; i++)
        {
            int top = Header + i * Lane;
            using var fill = new SolidBrush(i % 2 == 0 ? Color.White : Theme.Background);
            g.FillRectangle(fill, 0, top, Width, Lane);
            TextRenderer.DrawText(g, LaneNames[i], bold, new Point(13, top + 12), Theme.Muted);
            g.DrawLine(lines, 0, top, Width, top);
        }
        int start = scroll.Value;
        int end = start + Columns + 1;
        for (int i = start; i < end; i++)
        {
            int left = Gutter + Cell * (i - start);
            g.DrawLine(lines, left, Header, left, Height);
            if (i >= steps.Count)
                continue;
            TextRenderer.DrawText(g, $"{i + 1} · {offsets[i]}", Font,
                new Rectangle(left + 6, 5, Cell - 8, Header - 5), Theme.Muted,
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            var step = steps[i];
            var bounds = StepBounds(i);
            using var fill = new SolidBrush(step.Kind == ActionKind.Parallel ? Color.Gainsboro : TrackColors[Track(step.Kind)]);
            g.FillRectangle(fill, bounds);
            if (i == selected)
                g.DrawRectangle(marker, bounds);
            if (i == playing)
                g.DrawLine(active, bounds.Left, bounds.Bottom - 3, bounds.Right, bounds.Bottom - 3);
            bounds.Inflate(-6, 0);
            TextRenderer.DrawText(g, step.TypeName, bold, bounds, Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
        if (insert >= start && insert < end)
            g.DrawLine(marker, Gutter + Cell * (insert - start), Header - 3, Gutter + Cell * (insert - start), Height);
        if (steps.Count == 0)
            TextRenderer.DrawText(g, "把动作拖到轨道上，或点击动作菜单添加。", Font,
                new Point(Gutter + 14, Header + Lane * 2 + 12), Theme.Muted);
    }

    private static int Track(ActionKind kind) => kind switch
    {
        ActionKind.Text or ActionKind.Keys or ActionKind.KeyDown or ActionKind.KeyUp => 0,
        ActionKind.Click or ActionKind.MouseDown or ActionKind.MouseUp or ActionKind.Move or ActionKind.Drag or ActionKind.Wheel => 1,
        ActionKind.Launch => 2,
        ActionKind.Ai => 3,
        _ => 4,
    };

    private Rectangle StepBounds(int index) =>
        new(Gutter + Cell * (index - scroll.Value) + 5, Header + Track(steps[index].Kind) * Lane + 5, Cell - 10, Lane - 10);

    private int At(Point point)
    {
        int index = scroll.Value + (point.X - Gutter) / Cell;
        return index >= 0 && index < steps.Count && StepBounds(index).Contains(point) ? index : -1;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        int index = At(e.Location);
        if (index < 0 || e.Button != MouseButtons.Left)
            return;
        Focus();
        Selected?.Invoke(index);
        if (e.Clicks == 2)
            EditRequested?.Invoke(index);
        else
            dragOrigin = e.Location;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragOrigin is Point origin && e.Button == MouseButtons.Left &&
            Math.Abs(e.X - origin.X) + Math.Abs(e.Y - origin.Y) >= 8 && selected >= 0)
        {
            dragOrigin = null;
            DoDragDrop(selected, DragDropEffects.Move);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        dragOrigin = null;
        base.OnMouseUp(e);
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
            scroll.Value = Math.Min(MaxScroll, Math.Max(0, scroll.Value + direction));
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

    private int Insertion(DragEventArgs e) => Math.Min(steps.Count,
        scroll.Value + Math.Max(0, (PointToClient(new Point(e.X, e.Y)).X - Gutter + Cell / 2) / Cell));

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
