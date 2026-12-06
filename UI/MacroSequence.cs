using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class MacroSequence : UserControl
{
    private static readonly Color[] Accents =
    [
        Color.FromArgb(53, 93, 175), Color.FromArgb(53, 93, 175), Color.FromArgb(16, 113, 105),
        Color.FromArgb(143, 91, 27), Color.FromArgb(34, 100, 127), Color.FromArgb(113, 73, 162),
        Color.FromArgb(113, 73, 162), Color.FromArgb(113, 73, 162),
    ];
    private const TextFormatFlags TextStyle = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
        TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;

    private readonly VScrollBar scrollbar = new() { Dock = DockStyle.Right, SmallChange = 1, TabStop = false };
    private readonly ToolTip tip = new() { AutoPopDelay = 6000, InitialDelay = 500, ReshowDelay = 200 };
    private IReadOnlyList<MacroStep> steps = Array.Empty<MacroStep>();
    private int[] loopDepths = [];
    private int selected = -1;
    private int hovered = -1;
    private int playing = -1;
    private int insertion = -1;
    private int dragIndex = -1;
    private Point dragOrigin;
    private int lastDragScroll;
    private string unit = "ms";

    internal MacroSequence()
    {
        Dock = DockStyle.Fill;
        BackColor = Theme.Background;
        AccessibleName = "动作序列";
        DoubleBuffered = true;
        ResizeRedraw = true;
        AllowDrop = true;
        TabStop = true;
        Controls.Add(scrollbar);
        scrollbar.ValueChanged += (_, _) => Invalidate();
    }

    internal event Action<int>? Selected;
    internal event Action<int>? EditRequested;
    internal event Action<int>? PaletteRequested;
    internal event Action<ActionKind, int>? AddRequested;
    internal event Action<int, int>? MoveRequested;

    private int Px(int value) => (value * DeviceDpi + 48) / 96;
    private int PaddingSize => Px(14);
    private int Gap => Px(12);
    private int CardHeight => Px(78);
    private int RowPitch => CardHeight + Gap;
    private int BoardWidth => Math.Max(1, ClientSize.Width - scrollbar.Width);
    private int ContentWidth => Math.Max(1, BoardWidth - PaddingSize * 2);
    private int Columns => Math.Max(1, (ContentWidth + Gap) / (Px(158) + Gap));
    private int ColumnPitch => Math.Max(1, (ContentWidth + Gap) / Columns);
    private int VisibleRows => Math.Max(1, (ClientSize.Height - PaddingSize) / RowPitch);
    private int TotalRows => steps.Count / Columns + 1;
    private int MaxRow => Math.Max(0, TotalRows - VisibleRows);

    internal void ShowSteps(IReadOnlyList<MacroStep> items, int index, string timingUnit)
    {
        steps = items;
        selected = index;
        unit = timingUnit;
        loopDepths = new int[steps.Count];
        int depth = 0;
        for (int i = 0; i < steps.Count; i++)
        {
            if (steps[i].Kind == ActionKind.LoopEnd)
                depth = Math.Max(0, depth - 1);
            loopDepths[i] = depth;
            if (steps[i].Kind == ActionKind.LoopStart)
                depth++;
        }
        UpdateScroll();
        if (selected >= 0)
            Reveal(selected);
        Invalidate();
    }

    internal void SetPlaying(int index)
    {
        if (playing == index)
            return;
        playing = index;
        if (playing >= 0 && !ContainsFocus)
            Reveal(playing);
        Invalidate();
    }

    private void Reveal(int index)
    {
        int row = index / Columns;
        int first = scrollbar.Value;
        if (row < first || row >= first + VisibleRows)
            scrollbar.Value = Math.Min(MaxRow, Math.Max(0, row < first ? row : row - VisibleRows + 1));
    }

    private void UpdateScroll()
    {
        scrollbar.LargeChange = VisibleRows;
        scrollbar.Maximum = Math.Max(VisibleRows, TotalRows) - 1;
        scrollbar.Value = Math.Min(scrollbar.Value, MaxRow);
        scrollbar.Enabled = MaxRow > 0;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (scrollbar is not null)
            UpdateScroll();
    }

    private Rectangle CardBounds(int index)
    {
        int column = index % Columns;
        int row = index / Columns - scrollbar.Value;
        return new Rectangle(PaddingSize + column * ColumnPitch, PaddingSize + row * RowPitch,
            Math.Max(1, ColumnPitch - Gap), CardHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var caption = new Font(Font.FontFamily, Math.Max(7.8f, Font.SizeInPoints - 1.2f));
        using var keyFont = new Font(Font.FontFamily, Font.SizeInPoints + 0.5f, FontStyle.Bold);
        using var line = new Pen(Theme.BorderStrong);
        using var drop = new Pen(Theme.Accent, Px(3));
        int first = scrollbar.Value * Columns;
        int last = Math.Min(steps.Count, first + (VisibleRows + 1) * Columns - 1);
        for (int i = first; i <= last; i++)
        {
            var bounds = CardBounds(i);
            if (i < steps.Count)
            {
                var step = steps[i];
                var accent = step.Kind switch
                {
                    ActionKind.KeyDown => Color.FromArgb(15, 118, 110),
                    ActionKind.KeyUp => Color.FromArgb(113, 73, 162),
                    ActionKind.Parallel => Theme.Muted,
                    _ when step.IsPointer => Accents[(int)ActionKind.Click],
                    _ => Accents[(int)step.Kind],
                };
                if (i % Columns < Columns - 1)
                {
                    int midY = bounds.Top + bounds.Height / 2;
                    graphics.DrawLine(line, bounds.Right, midY, bounds.Right + Gap, midY);
                    int tipX = bounds.Right + Gap - Px(2);
                    graphics.DrawLine(line, tipX - Px(4), midY - Px(3), tipX, midY);
                    graphics.DrawLine(line, tipX - Px(4), midY + Px(3), tipX, midY);
                }
                DrawCard(graphics, bounds, i, accent);
                var title = new Rectangle(bounds.Left + Px(12), bounds.Top + Px(8), bounds.Width - Px(24), Px(20));
                string action = step.Kind switch
                {
                    ActionKind.KeyDown => "↓ 按下",
                    ActionKind.KeyUp => "↑ 松开",
                    ActionKind.Keys when step.Hold > 0 => "按住后松开",
                    _ => step.TypeName,
                };
                TextRenderer.DrawText(graphics, $"{i + 1:00}  {action}", caption, title, accent, TextStyle);
                if (i < loopDepths.Length && loopDepths[i] > 0)
                {
                    string loopBadge = loopDepths[i] == 1 ? "↻" : $"↻{loopDepths[i]}";
                    TextRenderer.DrawText(graphics, loopBadge, caption, title, Color.FromArgb(124, 58, 237),
                        TextStyle | TextFormatFlags.Right);
                }
                var description = new Rectangle(bounds.Left + Px(12), bounds.Top + Px(30), bounds.Width - Px(24), Px(27));
                if (description.Width <= 0)
                    continue;
                string value;
                if (step.IsKeyAction)
                {
                    value = new Hotkey(step.Modifiers, step.Key).ToString();
                    description.Width = Math.Min(description.Width, TextRenderer.MeasureText(graphics, value, keyFont,
                        new Size(int.MaxValue, int.MaxValue), TextStyle).Width + Px(16));
                    using var keyFill = new SolidBrush(Color.FromArgb(24, accent));
                    using var keyShape = Rounded(description);
                    graphics.FillPath(keyFill, keyShape);
                    description.Inflate(-Px(6), 0);

                    string timing = step.Hold > 0 ? $"{step.Hold:N0} {step.UnitLabel(unit)}" : "";
                    if (step.Repeat > 1)
                        timing += timing.Length == 0 ? $"×{step.Repeat}" : $"  ·  ×{step.Repeat}";
                    if (timing.Length > 0)
                    {
                        var footer = new Rectangle(title.Left, bounds.Top + Px(57), title.Width, Px(15));
                        TextRenderer.DrawText(graphics, timing, caption, footer, Theme.Muted, TextStyle);
                    }
                }
                else
                    value = step.Kind == ActionKind.Wait ? $"{step.Duration:N0} {step.UnitLabel(unit)}" : step.Description;
                TextRenderer.DrawText(graphics, value, keyFont, description,
                    step.Kind == ActionKind.Wait ? accent : Theme.Text, TextStyle);
            }
            else
            {
                bool addHovered = hovered == steps.Count;
                using var path = Rounded(bounds);
                if (addHovered)
                {
                    using var hoverFill = new SolidBrush(Theme.AccentLight);
                    graphics.FillPath(hoverFill, path);
                }
                using var dashed = new Pen(addHovered ? Theme.Accent : Theme.BorderStrong) { DashStyle = DashStyle.Dash };
                graphics.DrawPath(dashed, path);
                TextRenderer.DrawText(graphics, "＋  添加动作", keyFont, bounds, Theme.Accent,
                    TextStyle | TextFormatFlags.HorizontalCenter);
            }
            if (i == insertion)
                graphics.DrawLine(drop, bounds.Left - Px(5), bounds.Top + Px(2), bounds.Left - Px(5), bounds.Bottom - Px(2));
        }
    }

    private void DrawCard(Graphics graphics, Rectangle bounds, int index, Color accent)
    {
        bool isSelected = index == selected;
        bool isHovered = index == hovered && !isSelected;
        bool inLoop = index < loopDepths.Length && loopDepths[index] > 0;
        Color cardBack = isSelected ? Theme.AccentLight
            : isHovered ? Color.FromArgb(248, 250, 255)
            : inLoop ? Color.FromArgb(251, 249, 255)
            : Color.White;
        Color borderColor = isSelected ? Theme.Accent
            : index == playing ? Theme.Success
            : isHovered ? Color.FromArgb(147, 182, 245)
            : Theme.Border;
        using var path = Rounded(bounds);
        using var fill = new SolidBrush(cardBack);
        using var border = new Pen(borderColor, Px(isSelected || index == playing ? 2 : 1));
        using var stripe = new SolidBrush(accent);
        graphics.FillPath(fill, path);
        graphics.DrawPath(border, path);
        graphics.FillRectangle(stripe, bounds.Left + Px(1), bounds.Top + Px(11), Px(3), bounds.Height - Px(22));
        if (index == playing)
        {
            using var dot = new SolidBrush(Theme.Success);
            graphics.FillEllipse(dot, bounds.Right - Px(16), bounds.Top + Px(13), Px(7), Px(7));
        }
    }

    private GraphicsPath Rounded(Rectangle bounds)
    {
        int size = Math.Min(Px(14), bounds.Width);
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, size, size, 180, 90);
        path.AddArc(bounds.Right - size, bounds.Top, size, size, 270, 90);
        path.AddArc(bounds.Right - size, bounds.Bottom - size, size, size, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - size, size, size, 90, 90);
        path.CloseFigure();
        return path;
    }

    private int IndexAt(Point point)
    {
        if (point.X < PaddingSize || point.Y < PaddingSize)
            return -1;
        int column = (point.X - PaddingSize) / ColumnPitch;
        int row = scrollbar.Value + (point.Y - PaddingSize) / RowPitch;
        int index = row * Columns + column;
        return column < Columns && index <= steps.Count && CardBounds(index).Contains(point) ? index : -1;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        int index = IndexAt(e.Location);
        if (index == steps.Count && e.Button == MouseButtons.Left)
        {
            PaletteRequested?.Invoke(index);
            return;
        }
        if (e.Button == MouseButtons.Right || e.Button == MouseButtons.Left)
            Selected?.Invoke(index < steps.Count ? index : -1);
        if (index < 0 || index >= steps.Count || e.Button != MouseButtons.Left)
            return;
        if (e.Clicks == 2)
            EditRequested?.Invoke(index);
        else
        {
            dragIndex = index;
            dragOrigin = e.Location;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragIndex >= 0 && e.Button == MouseButtons.Left &&
            (Math.Abs(e.X - dragOrigin.X) >= Px(6) || Math.Abs(e.Y - dragOrigin.Y) >= Px(6)))
        {
            int index = dragIndex;
            dragIndex = -1;
            DoDragDrop(index, DragDropEffects.Move);
            return;
        }
        int nextHover = IndexAt(e.Location);
        if (nextHover != hovered)
        {
            hovered = nextHover;
            Cursor = hovered >= 0 ? Cursors.Hand : Cursors.Default;
            if (hovered >= 0 && hovered < steps.Count)
            {
                var step = steps[hovered];
                string desc = step.Kind == ActionKind.Wait ? $"{step.Duration} {step.UnitLabel(unit)}" : step.Description;
                tip.SetToolTip(this, $"第 {hovered + 1} 步 · {step.TypeName}\n{desc}\n双击编辑，拖动可调整顺序");
            }
            else if (hovered == steps.Count)
                tip.SetToolTip(this, "点击打开动作面板，在末尾添加新动作");
            else
                tip.SetToolTip(this, null);
            Invalidate();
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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            tip.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        dragIndex = -1;
        base.OnMouseUp(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        scrollbar.Value = Math.Min(MaxRow, Math.Max(0, scrollbar.Value - Math.Sign(e.Delta) * 2));
        base.OnMouseWheel(e);
    }

    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is
        Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.Enter || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!e.Alt && !e.Control && steps.Count > 0)
        {
            int next = e.KeyCode switch
            {
                Keys.Left => selected - 1,
                Keys.Right => selected + 1,
                Keys.Up => selected - Columns,
                Keys.Down => selected + Columns,
                Keys.Home => 0,
                Keys.End => steps.Count - 1,
                _ => int.MinValue,
            };
            if (next != int.MinValue)
            {
                Selected?.Invoke(Math.Max(0, Math.Min(steps.Count - 1, next)));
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

    protected override void OnDragEnter(DragEventArgs e) => PreviewDrop(e);
    protected override void OnDragOver(DragEventArgs e) => PreviewDrop(e);

    protected override void OnDragLeave(EventArgs e)
    {
        insertion = -1;
        Invalidate();
        base.OnDragLeave(e);
    }

    private void PreviewDrop(DragEventArgs e)
    {
        bool add = e.Data?.GetDataPresent(typeof(ActionKind)) == true;
        bool move = e.Data?.GetDataPresent(typeof(int)) == true;
        e.Effect = add ? DragDropEffects.Copy : move ? DragDropEffects.Move : DragDropEffects.None;
        if (e.Effect == DragDropEffects.None)
            return;

        var point = PointToClient(new Point(e.X, e.Y));
        int now = Environment.TickCount;
        if (unchecked((uint)(now - lastDragScroll)) >= 160)
        {
            int direction = point.Y < PaddingSize ? -1 : point.Y >= Height - PaddingSize ? 1 : 0;
            if (direction != 0)
            {
                scrollbar.Value = Math.Min(MaxRow, Math.Max(0, scrollbar.Value + direction));
                lastDragScroll = now;
            }
        }
        insertion = DropIndex(point);
        Invalidate();
    }

    private int DropIndex(Point point)
    {
        int row = scrollbar.Value + Math.Max(0, (point.Y - PaddingSize) / RowPitch);
        int column = Math.Min(Columns, Math.Max(0, (point.X - PaddingSize + ColumnPitch / 2) / ColumnPitch));
        return Math.Min(steps.Count, row * Columns + column);
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        insertion = -1;
        Invalidate();
        int index = DropIndex(PointToClient(new Point(e.X, e.Y)));
        if (e.Data?.GetData(typeof(ActionKind)) is ActionKind kind && Enum.IsDefined(typeof(ActionKind), kind))
            AddRequested?.Invoke(kind, index);
        else if (e.Data?.GetData(typeof(int)) is int from)
            MoveRequested?.Invoke(from, index > from ? index - 1 : index);
        base.OnDragDrop(e);
    }
}
