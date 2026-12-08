using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KeyboardTyper;

/// <summary>
/// Visual OMM-style button/key slot mapping canvas with Normal / G-Shift layer switcher,
/// generic Logitech HID++ device badge, and live physical button spy highlighting.
/// </summary>
internal sealed class MacroSlotBoard : UserControl
{
    private static Color Violet => Theme.Violet;
    private static Color VioletLight => Theme.VioletLight;
    private static Color VioletBorder => Theme.VioletBorder;

    private readonly Button normalLayerBtn = Theme.Button("常规层", subtle: true);
    private readonly Button gShiftLayerBtn = Theme.Button("G-Shift 层", subtle: true);
    private readonly Label gShiftKeyLabel = Theme.Label("G-Shift 键：未设置", 8.6f);
    private readonly Button setGShiftBtn = Theme.Button("设置", subtle: true);
    private readonly Button clearGShiftBtn = Theme.Button("×", subtle: true);
    private readonly Button spyBtn = Theme.Button("◎ 识别按键", subtle: true);
    private readonly Button refreshDeviceBtn = Theme.Button("↻ 设备", subtle: true);
    private readonly Label deviceInfoLabel = Theme.Label("◈ 正在检测罗技 HID++ 设备…", 8.4f);
    private readonly MouseSlotCanvas mouseCanvas = new();
    private readonly ListBox keySlots = new()
    {
        Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed,
        ItemHeight = 46, IntegralHeight = false, BackColor = Theme.Surface, AccessibleName = "键盘与其他触发槽位",
    };
    private readonly Label keyPanelTitle = Theme.Label("键盘与其他触发", 8.8f, bold: true);
    private readonly Button bindCurrentKeyBtn = Theme.Button("＋ 录入绑定当前宏", subtle: true);
    private readonly ContextMenuStrip slotMenu = new();
    private readonly Timer spyTimer = new() { Interval = 20 };

    private IReadOnlyList<MacroRecipe> schemeMacros = Array.Empty<MacroRecipe>();
    private MacroTrigger? schemeGShift;
    private Guid? activeMacroId;
    private IReadOnlyCollection<Guid> runningIds = Array.Empty<Guid>();
    private bool viewingGShift;
    private bool probingDevices;
    private bool hasProbedOnce;
    private bool spying;
    private TriggerHooks? spyHooks;
    private G502ButtonSession? spyG502;
    private TriggerRecording? spyRecording;
    private TriggerButton? highlightedButton;
    private int hoveredKeySlot = -1;

    internal event Action<Guid>? SelectMacroRequested;
    internal event Action<TriggerButton, bool>? BindCurrentToButtonRequested;
    internal event Action<TriggerBinding, bool>? BindCurrentToBindingRequested;
    internal event Action<Guid>? UnbindMacroRequested;
    internal event Action<Guid>? ToggleMacroEnabledRequested;
    internal event Action<MacroTrigger?>? GShiftTriggerChanged;
    internal event Action<string>? StatusChanged;

    internal bool ViewingGShift
    {
        get => viewingGShift;
        set
        {
            if (viewingGShift == value)
                return;
            viewingGShift = value;
            RefreshView();
        }
    }

    internal MacroSlotBoard()
    {
        Dock = DockStyle.Fill;
        BackColor = Theme.Background;
        AccessibleName = "键位映射板";

        normalLayerBtn.MinimumSize = new Size(74, 26);
        normalLayerBtn.Font = Theme.UiFont(8.6f, bold: true);
        normalLayerBtn.Padding = new Padding(8, 0, 8, 0);
        normalLayerBtn.Margin = new Padding(0, 0, 4, 0);
        gShiftLayerBtn.MinimumSize = new Size(88, 26);
        gShiftLayerBtn.Font = Theme.UiFont(8.6f, bold: true);
        gShiftLayerBtn.Padding = new Padding(8, 0, 8, 0);
        gShiftLayerBtn.Margin = new Padding(0, 0, 10, 0);

        gShiftKeyLabel.ForeColor = Theme.Muted;
        gShiftKeyLabel.Margin = new Padding(0, 5, 6, 0);
        setGShiftBtn.MinimumSize = new Size(44, 24);
        setGShiftBtn.Font = Theme.UiFont(8.3f);
        setGShiftBtn.Padding = new Padding(6, 0, 6, 0);
        setGShiftBtn.Margin = new Padding(0, 1, 3, 0);
        clearGShiftBtn.MinimumSize = new Size(26, 24);
        clearGShiftBtn.Font = Theme.UiFont(8.3f);
        clearGShiftBtn.Padding = new Padding(4, 0, 4, 0);
        clearGShiftBtn.Margin = new Padding(0, 1, 8, 0);
        clearGShiftBtn.Visible = false;

        spyBtn.MinimumSize = new Size(86, 26);
        spyBtn.Font = Theme.UiFont(8.5f);
        spyBtn.Padding = new Padding(7, 0, 7, 0);
        spyBtn.Margin = new Padding(0, 0, 4, 0);
        refreshDeviceBtn.MinimumSize = new Size(56, 26);
        refreshDeviceBtn.Font = Theme.UiFont(8.5f);
        refreshDeviceBtn.Padding = new Padding(6, 0, 6, 0);
        refreshDeviceBtn.Margin = Padding.Empty;

        var topLeft = Theme.Row(normalLayerBtn, gShiftLayerBtn, gShiftKeyLabel, setGShiftBtn, clearGShiftBtn);
        var topRight = Theme.Row(spyBtn, refreshDeviceBtn);
        var topBar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.Surface,
            Padding = new Padding(10, 6, 10, 6), Margin = Padding.Empty,
        };
        topBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        topBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topBar.Controls.Add(topLeft, 0, 0);
        topBar.Controls.Add(topRight, 1, 0);
        topBar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, topBar.Height - 1, topBar.Width, topBar.Height - 1);
        };

        deviceInfoLabel.AutoSize = false;
        deviceInfoLabel.Dock = DockStyle.Fill;
        deviceInfoLabel.AutoEllipsis = true;
        deviceInfoLabel.ForeColor = Theme.Muted;
        deviceInfoLabel.TextAlign = ContentAlignment.MiddleLeft;
        deviceInfoLabel.Margin = Padding.Empty;
        var deviceBar = new Panel
        {
            Dock = DockStyle.Fill, BackColor = Theme.SurfaceSubtle, Padding = new Padding(10, 0, 10, 0), Margin = Padding.Empty,
        };
        deviceBar.Controls.Add(deviceInfoLabel);
        deviceBar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, deviceBar.Height - 1, deviceBar.Width, deviceBar.Height - 1);
        };

        // Right keyboard/other triggers column
        keyPanelTitle.ForeColor = Theme.Muted;
        keyPanelTitle.Margin = new Padding(0, 0, 0, 6);
        bindCurrentKeyBtn.Dock = DockStyle.Top;
        bindCurrentKeyBtn.MinimumSize = new Size(0, 28);
        bindCurrentKeyBtn.ForeColor = Theme.Accent;
        bindCurrentKeyBtn.FlatAppearance.BorderColor = Theme.AccentBorder;
        bindCurrentKeyBtn.Margin = new Padding(0, 6, 0, 0);

        var rightCard = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = new Padding(10), Margin = new Padding(8, 8, 8, 8) };
        rightCard.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawRectangle(pen, 0, 0, rightCard.Width - 1, rightCard.Height - 1);
        };
        rightCard.Controls.Add(Theme.Stack(Padding.Empty,
            (keyPanelTitle, SizeType.AutoSize, 0),
            (keySlots, SizeType.Percent, 100),
            (bindCurrentKeyBtn, SizeType.AutoSize, 0)));

        var split = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, BackColor = Theme.Background,
        };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        split.Controls.Add(mouseCanvas, 0, 0);
        split.Controls.Add(rightCard, 1, 0);

        Controls.Add(Theme.Stack(Padding.Empty,
            (topBar, SizeType.Absolute, 40),
            (deviceBar, SizeType.Absolute, 26),
            (split, SizeType.Percent, 100)));

        normalLayerBtn.Click += (_, _) => ViewingGShift = false;
        gShiftLayerBtn.Click += (_, _) => ViewingGShift = true;
        setGShiftBtn.Click += (_, _) => CaptureGShiftKey();
        clearGShiftBtn.Click += (_, _) => GShiftTriggerChanged?.Invoke(null);
        spyBtn.Click += (_, _) => ToggleSpy();
        refreshDeviceBtn.Click += (_, _) => ProbeDevicesAsync();
        bindCurrentKeyBtn.Click += (_, _) => CaptureKeyForCurrentMacro();

        mouseCanvas.SlotClicked += OnMouseSlotClicked;
        mouseCanvas.SlotRightClicked += OnMouseSlotRightClicked;

        keySlots.DrawItem += DrawKeySlot;
        keySlots.MouseMove += (_, e) =>
        {
            int idx = keySlots.IndexFromPoint(e.Location);
            if (idx != hoveredKeySlot)
            {
                hoveredKeySlot = idx;
                keySlots.Invalidate();
            }
        };
        keySlots.MouseLeave += (_, _) => { hoveredKeySlot = -1; keySlots.Invalidate(); };
        keySlots.DoubleClick += (_, _) =>
        {
            if (keySlots.SelectedItem is MacroRecipe recipe)
                SelectMacroRequested?.Invoke(recipe.Id);
        };
        keySlots.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right && keySlots.IndexFromPoint(e.Location) is int idx && idx >= 0 &&
                keySlots.Items[idx] is MacroRecipe recipe)
            {
                keySlots.SelectedIndex = idx;
                ShowKeySlotContextMenu(recipe, e.Location);
            }
        };

        spyTimer.Tick += (_, _) => TickSpy();
        VisibleChanged += (_, _) =>
        {
            if (Visible && !hasProbedOnce)
                ProbeDevicesAsync();
            else if (!Visible)
                StopSpy();
        };
    }

    internal void UpdateState(IReadOnlyList<MacroRecipe> macros, MacroTrigger? gShiftTrigger, Guid? currentMacroId,
        IReadOnlyCollection<Guid> running)
    {
        schemeMacros = macros;
        schemeGShift = gShiftTrigger;
        activeMacroId = currentMacroId;
        runningIds = running;
        RefreshView();
    }

    internal void RefreshView()
    {
        int normalCount = schemeMacros.Count(m => m.Trigger is { Kind: not TriggerKind.Manual } t && (!t.IsInputBinding || !t.GShift));
        int gShiftCount = schemeMacros.Count(m => m.Trigger is { IsInputBinding: true, GShift: true });

        normalLayerBtn.Text = $"常规层 ({normalCount})";
        gShiftLayerBtn.Text = $"G-Shift 层 ({gShiftCount})";

        normalLayerBtn.BackColor = !viewingGShift ? Theme.AccentLight : Theme.Surface;
        normalLayerBtn.ForeColor = !viewingGShift ? Theme.Accent : Theme.Muted;
        normalLayerBtn.FlatAppearance.BorderColor = !viewingGShift ? Theme.Accent : Theme.Border;

        gShiftLayerBtn.BackColor = viewingGShift ? VioletLight : Theme.Surface;
        gShiftLayerBtn.ForeColor = viewingGShift ? Violet : Theme.Muted;
        gShiftLayerBtn.FlatAppearance.BorderColor = viewingGShift ? Violet : Theme.Border;

        if (schemeGShift is { IsInputBinding: true })
        {
            gShiftKeyLabel.Text = $"G-Shift：{TriggerBinding.From(schemeGShift)}";
            gShiftKeyLabel.ForeColor = Violet;
            clearGShiftBtn.Visible = true;
        }
        else
        {
            gShiftKeyLabel.Text = "G-Shift 键：未设置";
            gShiftKeyLabel.ForeColor = Theme.Muted;
            clearGShiftBtn.Visible = false;
        }

        // Map mouse buttons for the selected layer
        var byButton = new Dictionary<TriggerButton, MacroRecipe>();
        foreach (var macro in schemeMacros)
        {
            if (macro.Trigger is not { Kind: TriggerKind.MouseButton } t)
                continue;
            if (t.GShift != viewingGShift)
                continue;
            if (!byButton.ContainsKey(t.Button))
                byButton[t.Button] = macro;
        }
        TriggerButton? gShiftBtnEnum = schemeGShift is { Kind: TriggerKind.MouseButton } gs ? gs.Button : null;
        mouseCanvas.UpdateData(byButton, gShiftBtnEnum, activeMacroId, runningIds, viewingGShift, highlightedButton);

        // Populate keyboard & other triggers list
        keyPanelTitle.Text = viewingGShift ? "G-Shift 层键盘触发" : "键盘与其他触发";
        keySlots.BeginUpdate();
        keySlots.Items.Clear();
        foreach (var macro in schemeMacros)
        {
            var t = macro.Trigger;
            if (t is null || t.Kind == TriggerKind.Manual)
                continue;
            if (t.Kind == TriggerKind.MouseButton && MouseSlotCanvas.ContainsButton(t.Button))
                continue;
            if (viewingGShift)
            {
                if (t.IsInputBinding && t.GShift)
                    keySlots.Items.Add(macro);
            }
            else
            {
                if (!t.IsInputBinding || !t.GShift)
                    keySlots.Items.Add(macro);
            }
        }
        keySlots.EndUpdate();
    }

    internal void CaptureGShiftKey()
    {
        StopSpy();
        using var dialog = new TriggerCaptureDialog();
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK || dialog.Result is not TriggerBinding binding)
            return;
        var candidate = binding.ToTrigger();
        if (!candidate.IsValidGShiftKey())
        {
            StatusChanged?.Invoke($"「{binding}」不能作为 G-Shift 切换键（请选择单键、鼠标侧键或 G502 按钮，不能用组合键或滚轮）。");
            return;
        }
        GShiftTriggerChanged?.Invoke(candidate);
    }

    private void CaptureKeyForCurrentMacro()
    {
        StopSpy();
        using var dialog = new TriggerCaptureDialog();
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK || dialog.Result is not TriggerBinding binding)
            return;
        BindCurrentToBindingRequested?.Invoke(binding, viewingGShift && binding.Kind != TriggerKind.Shortcut);
    }

    private void OnMouseSlotClicked(TriggerButton button, MacroRecipe? bound)
    {
        if (schemeGShift is { Kind: TriggerKind.MouseButton } gs && gs.Button == button)
        {
            StatusChanged?.Invoke($"「{TriggerInput.NameOf(button)}」已设为当前方案的 G-Shift 切换键；按住它可触发 G-Shift 层的宏。");
            return;
        }
        if (bound is not null)
        {
            SelectMacroRequested?.Invoke(bound.Id);
            StatusChanged?.Invoke($"已定位到「{bound.Name}」（{TriggerInput.NameOf(button)}）。");
        }
        else
        {
            BindCurrentToButtonRequested?.Invoke(button, viewingGShift);
        }
    }

    private void OnMouseSlotRightClicked(TriggerButton button, MacroRecipe? bound, Point screenPoint)
    {
        slotMenu.Items.Clear();
        string btnName = TriggerInput.NameOf(button);
        string layerName = viewingGShift ? "G-Shift 层" : "常规层";

        if (bound is not null)
        {
            slotMenu.Items.Add($"打开编辑「{bound.Name}」", null, (_, _) => SelectMacroRequested?.Invoke(bound.Id));
            slotMenu.Items.Add(bound.Enabled ? "停用此宏触发器" : "启用此宏触发器", null, (_, _) => ToggleMacroEnabledRequested?.Invoke(bound.Id));
            slotMenu.Items.Add("解除此槽位绑定（改手动）", null, (_, _) => UnbindMacroRequested?.Invoke(bound.Id));
            slotMenu.Items.Add(new ToolStripSeparator());
        }

        slotMenu.Items.Add($"将当前宏绑定到「{btnName}」（{layerName}）", null, (_, _) => BindCurrentToButtonRequested?.Invoke(button, viewingGShift));
        if (!TriggerInput.IsPulse(TriggerKind.MouseButton, Keys.None, button))
        {
            bool isGShift = schemeGShift is { Kind: TriggerKind.MouseButton } gs && gs.Button == button;
            slotMenu.Items.Add(isGShift ? "取消 G-Shift 切换键" : $"设为 G-Shift 切换键（{btnName}）", null, (_, _) =>
                GShiftTriggerChanged?.Invoke(isGShift ? null : new MacroTrigger { Kind = TriggerKind.MouseButton, Button = button }));
        }
        slotMenu.Show(screenPoint);
    }

    private void ShowKeySlotContextMenu(MacroRecipe recipe, Point clientPoint)
    {
        slotMenu.Items.Clear();
        slotMenu.Items.Add($"打开编辑「{recipe.Name}」", null, (_, _) => SelectMacroRequested?.Invoke(recipe.Id));
        slotMenu.Items.Add(recipe.Enabled ? "停用此宏触发器" : "启用此宏触发器", null, (_, _) => ToggleMacroEnabledRequested?.Invoke(recipe.Id));
        slotMenu.Items.Add("解除触发绑定（改手动）", null, (_, _) => UnbindMacroRequested?.Invoke(recipe.Id));
        slotMenu.Show(keySlots, clientPoint);
    }

    private void ProbeDevicesAsync()
    {
        if (probingDevices)
            return;
        probingDevices = true;
        hasProbedOnce = true;
        deviceInfoLabel.Text = "◈ 正在扫描罗技 HID++ 设备…";
        deviceInfoLabel.ForeColor = Theme.Muted;
        Task.Run(() =>
        {
            try { return LogitechHid.DiscoverDevices(); }
            catch { return Array.Empty<LogitechDeviceInfo>(); }
        }).ContinueWith(t =>
        {
            if (IsDisposed)
                return;
            BeginInvoke((Action)(() =>
            {
                probingDevices = false;
                var devices = t.Result;
                if (devices.Count == 0)
                {
                    deviceInfoLabel.Text = "◈ 通用键鼠模式 · 未检测到罗技 HID++ 设备（键鼠及 G-Shift 双层触发均可直接使用）";
                    deviceInfoLabel.ForeColor = Theme.Muted;
                }
                else
                {
                    deviceInfoLabel.Text = "◈ 已识别：" + string.Join("  |  ", devices.Select(d => d.Summary));
                    deviceInfoLabel.ForeColor = Theme.Success;
                }
            }));
        });
    }

    private void ToggleSpy()
    {
        if (spying)
            StopSpy();
        else
            StartSpy();
    }

    private void StartSpy()
    {
        if (spying)
            return;
        spying = true;
        highlightedButton = null;
        spyRecording = new TriggerRecording();
        spyHooks = new TriggerHooks(() => false, (_, _) => { }, capture: OnSpyInput);
        spyHooks.Install();
        spyG502 = new G502ButtonSession(capture: true);
        spyBtn.Text = "⬤ 请按键…";
        spyBtn.BackColor = Theme.DangerLight;
        spyBtn.ForeColor = Theme.Danger;
        spyBtn.FlatAppearance.BorderColor = Theme.DangerBorder;
        StatusChanged?.Invoke("按键识别已开启：请按下键盘键、鼠标键或罗技 G502 按钮，对应槽位将高亮定位。");
        spyTimer.Start();
    }

    private void StopSpy()
    {
        if (!spying)
            return;
        spying = false;
        spyTimer.Stop();
        spyHooks?.Dispose();
        spyHooks = null;
        spyG502?.Dispose();
        spyG502 = null;
        spyRecording = null;
        spyBtn.Text = "◎ 识别按键";
        spyBtn.BackColor = Theme.SurfaceSubtle;
        spyBtn.ForeColor = Theme.Text;
        spyBtn.FlatAppearance.BorderColor = Theme.Border;
    }

    private bool OnSpyInput(TriggerHooks.TriggerEvent input, Point? point)
    {
        if (!spying || spyRecording is null)
            return false;
        if (input.Kind == TriggerKind.MouseButton && input.Button == TriggerButton.Left && point is Point pt &&
            spyBtn.RectangleToScreen(spyBtn.ClientRectangle).Contains(pt))
            return false;
        return spyRecording.Read(input, inside: true);
    }

    private void TickSpy()
    {
        if (!spying || spyRecording is null)
            return;
        spyG502?.Drain((input, _) => OnSpyInput(input, Cursor.Position));
        if (spyRecording.Result is not TriggerBinding detected)
            return;
        StopSpy();

        if (detected.Button is TriggerButton btn && MouseSlotCanvas.ContainsButton(btn))
        {
            highlightedButton = btn;
            RefreshView();
            var matches = TriggerOverviewDialog.FindMatchingMacros(schemeMacros, detected);
            if (matches.Count > 0)
            {
                bool inGShift = matches.All(m => m.Trigger?.GShift == true);
                if (inGShift != viewingGShift)
                    ViewingGShift = inGShift;
                StatusChanged?.Invoke($"已识别「{detected}」→ 已绑定：{string.Join("、", matches.Select(m => $"「{m.Name}」"))}。");
            }
            else if (schemeGShift is { IsInputBinding: true } && TriggerBinding.From(schemeGShift).Matches(detected))
            {
                StatusChanged?.Invoke($"已识别「{detected}」→ 当前方案的 G-Shift 切换键。");
            }
            else
            {
                StatusChanged?.Invoke($"已识别「{detected}」→ 当前层尚未绑定宏，点击高亮槽位即可绑定当前宏。");
            }
        }
        else
        {
            var matches = TriggerOverviewDialog.FindMatchingMacros(schemeMacros, detected);
            if (matches.Count > 0)
            {
                keySlots.SelectedItem = matches[0];
                StatusChanged?.Invoke($"已识别「{detected}」→ 已定位宏「{matches[0].Name}」。");
            }
            else
            {
                StatusChanged?.Invoke($"已识别「{detected}」，当前方案中暂无宏绑定此按键。");
            }
        }
    }

    private void DrawKeySlot(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= keySlots.Items.Count || keySlots.Items[e.Index] is not MacroRecipe macro)
            return;
        bool sel = (e.State & DrawItemState.Selected) != 0;
        bool hov = !sel && e.Index == hoveredKeySlot;
        bool isCurrent = macro.Id == activeMacroId;
        bool isGShift = macro.Trigger is { IsInputBinding: true, GShift: true };
        Color accent = isGShift ? Violet : Theme.Accent;
        Color back = sel ? (isGShift ? VioletLight : Theme.AccentLight) : hov ? Theme.SurfaceSubtle : Theme.Surface;

        using var bg = new SolidBrush(back);
        e.Graphics.FillRectangle(bg, e.Bounds);
        if (isCurrent)
        {
            using var bar = new SolidBrush(accent);
            e.Graphics.FillRectangle(bar, e.Bounds.Left, e.Bounds.Top + 6, 3, e.Bounds.Height - 12);
        }

        string triggerText = macro.Trigger is null ? "手动" : FormatTriggerChip(macro.Trigger);
        var top = new Rectangle(e.Bounds.Left + 10, e.Bounds.Top + 4, e.Bounds.Width - 16, 20);
        var sub = new Rectangle(e.Bounds.Left + 10, e.Bounds.Top + 23, e.Bounds.Width - 16, 18);
        using var f1 = Theme.UiFont(8.8f, bold: true);
        using var f2 = Theme.UiFont(8.1f);
        TextRenderer.DrawText(e.Graphics, triggerText, f1, top, macro.Enabled ? accent : Theme.Muted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        string title = (runningIds.Contains(macro.Id) ? "● " : "") + macro.Name + (macro.Enabled ? "" : " (已停用)");
        TextRenderer.DrawText(e.Graphics, title, f2, sub, macro.Enabled ? Theme.Text : Theme.Muted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

        using var sep = new Pen(Theme.Separator);
        e.Graphics.DrawLine(sep, e.Bounds.Left + 6, e.Bounds.Bottom - 1, e.Bounds.Right - 6, e.Bounds.Bottom - 1);
    }

    private static string FormatTriggerChip(MacroTrigger t) => t.Kind switch
    {
        TriggerKind.Shortcut => $"⌨ {TriggerBinding.From(t)}",
        TriggerKind.Key => $"{(t.GShift ? "[G] " : "")}⌨ {TriggerBinding.From(t)} · {t.Mode}",
        TriggerKind.MouseButton => $"{(t.GShift ? "[G] " : "")}◈ {TriggerBinding.From(t)} · {t.Mode}",
        TriggerKind.Interval => $"⏱ 每 {t.Seconds}s · {t.TargetExe}",
        TriggerKind.Daily => $"◷ {t.MinuteOfDay / 60:00}:{t.MinuteOfDay % 60:00} · {t.TargetExe}",
        TriggerKind.Foreground => $"▣ {t.TargetExe}",
        _ => "手动",
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopSpy();
            spyTimer.Dispose();
            slotMenu.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>
    /// Custom anti-aliased interactive mouse schematic with 11 clickable OMM-style button callout cards.
    /// </summary>
    private sealed class MouseSlotCanvas : Control
    {
        private readonly struct SlotDef(TriggerButton button, string title, bool rightSide, int row, float anchorX, float anchorY)
        {
            internal TriggerButton Button { get; } = button;
            internal string Title { get; } = title;
            internal bool RightSide { get; } = rightSide;
            internal int Row { get; } = row;
            internal float AnchorX { get; } = anchorX; // normalized 0..1 inside mouse body rect
            internal float AnchorY { get; } = anchorY;
        }

        private static readonly SlotDef[] Slots =
        [
            new(TriggerButton.Left, "鼠标左键", false, 0, 0.28f, 0.14f),
            new(TriggerButton.G502G8, "G8 · DPI＋", false, 1, 0.14f, 0.25f),
            new(TriggerButton.G502G7, "G7 · DPI−", false, 2, 0.12f, 0.35f),
            new(TriggerButton.XButton2, "侧键 2 · 前进", false, 3, 0.08f, 0.47f),
            new(TriggerButton.XButton1, "侧键 1 · 后退", false, 4, 0.08f, 0.59f),
            new(TriggerButton.G502G6, "G6 · 狙击/切档", false, 5, 0.11f, 0.71f),

            new(TriggerButton.Right, "鼠标右键", true, 0, 0.74f, 0.14f),
            new(TriggerButton.Middle, "鼠标中键", true, 1, 0.50f, 0.22f),
            new(TriggerButton.G502TiltLeft, "滚轮左拨", true, 2, 0.46f, 0.28f),
            new(TriggerButton.G502TiltRight, "滚轮右拨", true, 3, 0.56f, 0.28f),
            new(TriggerButton.G502G9, "G9 · 切方案", true, 4, 0.50f, 0.42f),
        ];

        private Dictionary<TriggerButton, MacroRecipe> bindings = new();
        private TriggerButton? gShiftButton;
        private Guid? activeMacroId;
        private IReadOnlyCollection<Guid> runningIds = Array.Empty<Guid>();
        private bool gShiftLayer;
        private TriggerButton? highlighted;
        private TriggerButton? hovered;
        private readonly Dictionary<TriggerButton, Rectangle> hitRects = new();

        internal event Action<TriggerButton, MacroRecipe?>? SlotClicked;
        internal event Action<TriggerButton, MacroRecipe?, Point>? SlotRightClicked;

        internal static bool ContainsButton(TriggerButton button) => Slots.Any(s => s.Button == button);

        internal MouseSlotCanvas()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Background;
            DoubleBuffered = true;
            ResizeRedraw = true;
            Margin = new Padding(8, 8, 0, 8);
        }

        internal void UpdateData(Dictionary<TriggerButton, MacroRecipe> map, TriggerButton? gShiftBtn,
            Guid? currentId, IReadOnlyCollection<Guid> running, bool isGShift, TriggerButton? spyHighlight)
        {
            bindings = map;
            gShiftButton = gShiftBtn;
            activeMacroId = currentId;
            runningIds = running;
            gShiftLayer = isGShift;
            highlighted = spyHighlight;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            hitRects.Clear();

            int w = ClientSize.Width;
            int h = ClientSize.Height;
            if (w < 120 || h < 120)
                return;

            // Card outer frame
            var outer = new Rectangle(0, 0, w - 1, h - 1);
            using (var bg = new SolidBrush(Theme.Surface))
                g.FillRectangle(bg, outer);
            using (var bdr = new Pen(Theme.Border))
                g.DrawRectangle(bdr, outer);

            int pad = 12;
            int cardW = Math.Max(92, Math.Min(156, (w - 150) / 2));
            int mouseW = Math.Max(78, Math.Min(122, w - cardW * 2 - pad * 4));
            int mouseH = Math.Max(150, Math.Min(245, h - pad * 3));
            var mouseRect = new Rectangle((w - mouseW) / 2, (h - mouseH) / 2, mouseW, mouseH);

            DrawMouseBody(g, mouseRect);

            int rowCount = 6;
            int slotGap = 6;
            int slotH = Math.Max(34, Math.Min(46, (h - pad * 2 - slotGap * (rowCount - 1)) / rowCount));
            int totalSlotsH = rowCount * slotH + (rowCount - 1) * slotGap;
            int startY = Math.Max(pad, (h - totalSlotsH) / 2);

            Color layerAccent = gShiftLayer ? Violet : Theme.Accent;
            Color layerLight = gShiftLayer ? VioletLight : Theme.AccentLight;

            using var titleFont = Theme.UiFont(7.9f, bold: true);
            using var valFont = Theme.UiFont(8.4f, bold: true);
            using var mutedFont = Theme.UiFont(8.0f);

            foreach (var slot in Slots)
            {
                int x = slot.RightSide ? w - pad - cardW : pad;
                int y = startY + slot.Row * (slotH + slotGap);
                var rect = new Rectangle(x, y, cardW, slotH);
                hitRects[slot.Button] = rect;

                bool isGShiftKey = gShiftButton == slot.Button;
                bindings.TryGetValue(slot.Button, out var bound);
                bool isHovered = hovered == slot.Button;
                bool isSpy = highlighted == slot.Button;
                bool isRunning = bound is not null && runningIds.Contains(bound.Id);
                bool isCurrent = bound is not null && bound.Id == activeMacroId;

                // Leader line from mouse physical anchor to callout badge
                int ax = mouseRect.Left + (int)(mouseRect.Width * slot.AnchorX);
                int ay = mouseRect.Top + (int)(mouseRect.Height * slot.AnchorY);
                int cx = slot.RightSide ? rect.Left : rect.Right;
                int cy = rect.Top + rect.Height / 2;

                Color lineColor = isSpy ? Theme.Warning : isGShiftKey ? Violet : bound is not null ? layerAccent : Theme.BorderStrong;
                using (var lp = new Pen(lineColor, isSpy || isHovered ? 2f : 1.1f))
                {
                    int midX = slot.RightSide ? mouseRect.Right + (rect.Left - mouseRect.Right) / 2 : rect.Right + (mouseRect.Left - rect.Right) / 2;
                    g.DrawLines(lp, new Point[] { new(ax, ay), new(midX, ay), new(midX, cy), new(cx, cy) });
                }
                using (var dotBrush = new SolidBrush(lineColor))
                    g.FillEllipse(dotBrush, ax - 3, ay - 3, 6, 6);

                Color cardBack = isSpy ? Theme.WarningLight
                    : isGShiftKey ? VioletLight
                    : bound is not null ? (isCurrent || isHovered ? layerLight : Theme.Current.CardHover)
                    : isHovered ? Theme.SurfaceSubtle : Theme.Surface;
                Color cardBorder = isSpy ? Theme.Warning
                    : isGShiftKey ? Violet
                    : isRunning ? Theme.Success
                    : bound is not null ? (isCurrent || isHovered ? layerAccent : Theme.AccentBorder)
                    : isHovered ? Theme.Accent : Theme.Border;

                using (var path = Theme.RoundedRect(rect, 6))
                using (var fill = new SolidBrush(cardBack))
                using (var pen = new Pen(cardBorder, isSpy || isCurrent || isGShiftKey ? 1.8f : 1f))
                {
                    g.FillPath(fill, path);
                    g.DrawPath(pen, path);
                }

                var titleRect = new Rectangle(rect.Left + 8, rect.Top + 3, rect.Width - 16, 15);
                var valRect = new Rectangle(rect.Left + 8, rect.Top + 17, rect.Width - 16, rect.Height - 19);
                const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

                TextRenderer.DrawText(g, slot.Title, titleFont, titleRect,
                    isGShiftKey ? Violet : bound is not null ? layerAccent : Theme.Muted, flags);

                if (isGShiftKey)
                {
                    TextRenderer.DrawText(g, "★ G-Shift 切换键", valFont, valRect, Violet, flags);
                }
                else if (bound is not null)
                {
                    string prefix = isRunning ? "● " : "";
                    string suffix = bound.Enabled ? "" : " (停用)";
                    TextRenderer.DrawText(g, prefix + bound.Name + suffix, valFont, valRect,
                        bound.Enabled ? Theme.Text : Theme.Muted, flags);
                }
                else
                {
                    TextRenderer.DrawText(g, isHovered ? "＋ 绑定当前宏" : "未绑定", mutedFont, valRect,
                        isHovered ? layerAccent : Theme.Faint, flags);
                }
            }
        }

        private void DrawMouseBody(Graphics g, Rectangle r)
        {
            Color bodyFill = gShiftLayer ? VioletLight : Theme.Current.MouseBody;
            Color bodyStroke = gShiftLayer ? VioletBorder : Theme.Current.MouseBodyStroke;
            int radius = Math.Min(r.Width / 2, 46);
            using var bodyPath = Theme.RoundedRect(r, radius);
            using var fill = new SolidBrush(bodyFill);
            using var stroke = new Pen(bodyStroke, 1.8f);
            g.FillPath(fill, bodyPath);
            g.DrawPath(stroke, bodyPath);

            // Split top buttons & palm separator
            int splitY = r.Top + (int)(r.Height * 0.38f);
            int midX = r.Left + r.Width / 2;
            using var detailPen = new Pen(bodyStroke, 1.2f);
            g.DrawLine(detailPen, r.Left + 4, splitY, r.Right - 4, splitY);
            g.DrawLine(detailPen, midX, r.Top + 2, midX, splitY);

            // Scroll wheel
            int wheelW = Math.Max(12, r.Width / 7);
            int wheelH = Math.Max(26, r.Height / 6);
            var wheelRect = new Rectangle(midX - wheelW / 2, r.Top + (int)(r.Height * 0.14f), wheelW, wheelH);
            using var wheelPath = Theme.RoundedRect(wheelRect, 5);
            using var wheelFill = new SolidBrush(Theme.Surface);
            g.FillPath(wheelFill, wheelPath);
            g.DrawPath(detailPen, wheelPath);

            // Layer watermark on mouse palm
            var palmRect = new Rectangle(r.Left + 6, r.Top + (int)(r.Height * 0.60f), r.Width - 12, 34);
            using var badgeFont = Theme.UiFont(8.5f, bold: true);
            TextRenderer.DrawText(g, gShiftLayer ? "G-SHIFT" : "NORMAL", badgeFont, palmRect,
                gShiftLayer ? Violet : Theme.Faint,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }

        private TriggerButton? HitTest(Point pt)
        {
            foreach (var kv in hitRects)
                if (kv.Value.Contains(pt))
                    return kv.Key;
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var next = HitTest(e.Location);
            if (next != hovered)
            {
                hovered = next;
                Cursor = hovered.HasValue ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (hovered.HasValue)
            {
                hovered = null;
                Cursor = Cursors.Default;
                Invalidate();
            }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (HitTest(e.Location) is not TriggerButton btn)
                return;
            bindings.TryGetValue(btn, out var bound);
            if (e.Button == MouseButtons.Left)
                SlotClicked?.Invoke(btn, bound);
            else if (e.Button == MouseButtons.Right)
                SlotRightClicked?.Invoke(btn, bound, PointToScreen(e.Location));
        }
    }
}
