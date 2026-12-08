using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class MacroPage : UserControl
{
    private const long MaxHold = 86_400_000;
    private readonly MacroLibrary storage;
    private readonly Func<string> readClipboard;
    private MacroWorkspace workspace;
    private readonly ComboBox schemes = Picker("宏方案");
    private readonly ListBox presets = new()
    {
        Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None, AccessibleName = "宏库",
        BackColor = Theme.Surface,
    };
    private readonly TextBox filter = new() { Dock = DockStyle.Fill, AccessibleName = "搜索宏" };
    private readonly Button clearFilter = new()
    {
        Text = "×", Width = 24, Height = 24, FlatStyle = FlatStyle.Flat, Visible = false,
        BackColor = Theme.SurfaceSubtle, ForeColor = Theme.Muted, Cursor = Cursors.Hand,
        Margin = new Padding(4, 0, 0, 0), AccessibleName = "清空搜索", TabStop = false,
    };
    private readonly TextBox name = new()
    {
        Dock = DockStyle.Fill, MaxLength = 100, AccessibleName = "宏名称",
        Font = Theme.UiFont(10.5f, bold: true),
    };
    private readonly CheckBox favorite = new() { Text = "收藏", AutoSize = true, AccessibleName = "收藏宏", Margin = new Padding(6, 7, 8, 0) };
    private readonly MacroSequence sequence = new();
    private readonly MacroTimeline timeline = new();
    private readonly MacroSlotBoard slotBoard = new() { Visible = false };
    private readonly ListView stepsView = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
        HeaderStyle = ColumnHeaderStyle.Nonclickable, HideSelection = false, AccessibleName = "宏步骤",
        BorderStyle = BorderStyle.None, Visible = false, BackColor = Theme.Surface,
    };
    private readonly Panel board = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 6), BackColor = Theme.Background };
    private readonly Panel timelinePane = new() { Dock = DockStyle.Fill, BackColor = Theme.Background, Visible = false };
    private readonly Button play = Theme.Button("▶ 运行宏", primary: true);
    private readonly Button preflight = Theme.Button("预检", subtle: true);
    private readonly Button stop = Theme.Button("全部停止", danger: true);
    private readonly Button save = Theme.Button("保存");
    private readonly Button revert = Theme.Button("↺ 还原", subtle: true);
    private readonly Button record = Theme.Button("⏺ 录制", subtle: true);
    private readonly Button edit = Theme.Button("编辑");
    private readonly Button copy = Theme.Button("复制");
    private readonly Button remove = Theme.Button("移除", danger: true);
    private readonly Button up = Theme.Button("↑ 上移");
    private readonly Button down = Theme.Button("↓ 下移");
    private readonly Button undo = Theme.Button("↶ 撤销", subtle: true);
    private readonly Button redo = Theme.Button("↷ 重做", subtle: true);
    private readonly Button triggerSummary = Theme.Button("触发：手动 · ms ▾", subtle: true);
    private readonly Panel noticeBanner = new() { Dock = DockStyle.Fill, Visible = false, Margin = new Padding(0, 6, 0, 0), Padding = new Padding(10, 4, 10, 4) };
    private readonly Label noticeText = Theme.Label("", 8.8f);
    private readonly Button noticeAction = Theme.Button("", subtle: true);
    private Action? noticeHandler;
    private readonly Panel recordBar = new() { Dock = DockStyle.Fill, Visible = false, BackColor = Theme.DangerLight, Margin = new Padding(0, 6, 0, 0), Padding = new Padding(10, 4, 10, 4) };
    private readonly Label recordStatus = Theme.Label("", 8.8f, bold: true);
    private readonly CheckBox recordDelays = new() { Text = "真实延迟", Checked = true, AutoSize = true, Margin = new Padding(8, 5, 4, 0), Font = Theme.UiFont(8.5f), ForeColor = Theme.Text };
    private readonly CheckBox recordMouse = new() { Text = "含鼠标", Checked = true, AutoSize = true, Margin = new Padding(4, 5, 8, 0), Font = Theme.UiFont(8.5f), ForeColor = Theme.Text };
    private readonly Button stopRecord = Theme.Button("■ 停止并插入", primary: true);
    private readonly Button cancelRecord = Theme.Button("取消", subtle: true);
    private readonly Timer recordTimer = new() { Interval = 50 };
    private readonly Stopwatch recordClock = new();
    private TriggerHooks? recordHooks;
    private MacroRecorder? activeRecorder;
    private bool recording;
    private bool armedBeforeRecord;
    private readonly ContextMenuStrip triggerQuickMenu = new();
    private readonly ToolStripMenuItem delete = new("删除当前宏");
    private readonly Label state = Theme.Label("", 8.5f, bold: true);
    private readonly Label detail = Theme.Label("", 9f);
    private readonly Label totalSummary = Theme.Label("", 8.5f);
    private readonly Label inlineUnit = Theme.Label("", 9f);
    private readonly NumericUpDown inlineValue = new() { Width = 88, AccessibleName = "等待量或循环次数" };
    private readonly FlowLayoutPanel waitPresets = Theme.Row();
    private readonly FlowLayoutPanel inlineEditor;
    private readonly TableLayoutPanel inlineRow;
    private readonly FlowLayoutPanel palette = Theme.Row();
    private readonly Label paletteLocation = Theme.Label("", 8.8f);
    private readonly CheckBox pinPalette = new() { Text = "添加后保持展开", AutoSize = true, Margin = new Padding(12, 2, 0, 0), ForeColor = Theme.Muted, Font = Theme.UiFont(8.5f) };
    private readonly Panel paletteArea;
    private readonly RadioButton sequenceView = ViewOption("序列");
    private readonly RadioButton timelineView = ViewOption("时间轴");
    private readonly RadioButton listView = ViewOption("列表");
    private readonly RadioButton slotBoardView = ViewOption("键位板");
    private readonly CheckBox arm = new()
    {
        Text = "启用全部触发器", AutoSize = false, Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty, Cursor = Cursors.Hand,
    };
    private readonly Panel armBanner = new() { Dock = DockStyle.Fill, Padding = new Padding(10, 0, 10, 0), Margin = new Padding(0, 8, 0, 8) };
    private readonly ToolTip tips = new() { AutoPopDelay = 6000, InitialDelay = 450, ReshowDelay = 200 };
    private int hoveredPreset = -1;
    private readonly ContextMenuStrip menus = new();
    private readonly ContextMenuStrip presetMenu = new();
    private readonly ContextMenuStrip schemeMenu = new();
    private readonly ContextMenuStrip stepMenu = new();
    private readonly List<(List<MacroStep> Steps, int Selection)> undoSteps = [];
    private readonly List<(List<MacroStep> Steps, int Selection)> redoSteps = [];
    private List<MacroStep> steps = [];
    private MacroStep[] savedSteps = [];
    private string savedName = "";
    private ClockSettings? savedClock;
    private MacroTrigger? savedTrigger;
    private bool savedAllowProgram;
    private bool savedFavorite;
    private bool triggerEnabled = true, savedTriggerEnabled = true;
    private bool lockTarget, savedLockTarget;
    private Guid? activeId;
    private ClockSettings? clock;
    private MacroTrigger? trigger;
    private bool allowProgram;
    private bool loading;
    private bool dirty;
    private bool temporary;
    private IReadOnlyCollection<Guid> runningIds = Array.Empty<Guid>();
    private readonly Dictionary<Guid, string> progresses = [];
    private bool running => runningIds.Contains(draftId);
    private int selected = -1;
    private int paletteIndex;
    private Guid draftId = Guid.NewGuid();

    internal event Action<string>? StatusChanged;
    internal event Action? PlayRequested;
    internal event Action? StopRequested;
    internal event Action<Guid>? StopCurrentRequested;
    internal event Action? WorkspaceChanged;
    internal event Action? ShortcutSettingsRequested;
    internal event Action? LogRequested;
    internal event Action? PreflightRequested;

    internal MacroPage(MacroLibrary? library, Func<string>? readClipboard = null)
    {
        storage = library ?? new MacroLibrary();
        this.readClipboard = readClipboard ?? (() => Clipboard.GetText(TextDataFormat.UnicodeText));
        workspace = storage.Load();
        var schemeOptions = Theme.Button("方案 ▾", subtle: true);
        schemeOptions.MinimumSize = new Size(58, 28);
        schemeOptions.Padding = new Padding(6, 0, 6, 0);
        schemeOptions.Margin = Padding.Empty;
        var create = Theme.Button("＋ 新建宏", subtle: true);
        create.ForeColor = Theme.Accent;
        create.FlatAppearance.BorderColor = Theme.AccentBorder;
        var paste = Theme.Button("粘贴临时文字");
        var options = Theme.Button("更多 ▾", subtle: true);
        var add = Theme.Button("＋ 添加动作");
        add.Name = "addAction";
        add.ForeColor = Theme.Accent;
        add.FlatAppearance.BorderColor = Theme.AccentBorder;
        add.BackColor = Theme.AccentLight;
        var applyInline = Theme.Button("应用");
        applyInline.MinimumSize = new Size(52, 26);

        foreach (int presetMs in new[] { 50, 100, 250, 500, 1000 })
        {
            var chip = Theme.Button(presetMs >= 1000 ? "1s" : $"{presetMs}", subtle: true);
            chip.MinimumSize = new Size(34, 24);
            chip.Font = Theme.UiFont(8.2f);
            chip.Padding = new Padding(5, 0, 5, 0);
            chip.Margin = new Padding(0, 2, 4, 0);
            int val = presetMs;
            chip.Click += (_, _) =>
            {
                if (selected >= 0 && steps[selected].Kind == ActionKind.Wait)
                {
                    inlineValue.Value = Math.Min(inlineValue.Maximum, Math.Max(inlineValue.Minimum, val));
                    ApplyInline();
                }
            };
            waitPresets.Controls.Add(chip);
        }
        waitPresets.Dock = DockStyle.None;
        waitPresets.Margin = new Padding(0, 0, 6, 0);

        inlineUnit.Margin = new Padding(4, 6, 8, 0);
        inlineValue.Margin = new Padding(0, 3, 0, 0);
        inlineEditor = Theme.Row(waitPresets, inlineValue, inlineUnit, applyInline);
        inlineEditor.Dock = DockStyle.None;
        inlineRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 4),
        };
        inlineRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        inlineRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        inlineRow.Controls.Add(detail, 0, 0);
        inlineRow.Controls.Add(inlineEditor, 1, 0);

        state.Padding = new Padding(7, 2, 7, 2);
        state.Margin = new Padding(8, 5, 4, 0);
        detail.ForeColor = Theme.Muted;
        detail.AutoSize = false;
        detail.MinimumSize = new Size(0, 28);
        detail.Dock = DockStyle.Fill;
        detail.AutoEllipsis = true;
        detail.UseMnemonic = false;
        detail.TextAlign = ContentAlignment.MiddleLeft;

        // Timeline pane with zoom bar
        Button ZoomChip(string text, int pct)
        {
            var btn = Theme.Button(text);
            btn.MinimumSize = new Size(46, 24);
            btn.Font = Theme.UiFont(8.5f);
            btn.Padding = new Padding(6, 0, 6, 0);
            btn.Margin = new Padding(0, 0, 4, 0);
            btn.Click += (_, _) => timeline.ZoomPercent = pct;
            return btn;
        }
        var zoom50 = ZoomChip("50%", 50);
        var zoom100 = ZoomChip("100%", 100);
        var zoom200 = ZoomChip("200%", 200);
        void SyncZoomButtons()
        {
            foreach (var (btn, pct) in new[] { (zoom50, 50), (zoom100, 100), (zoom200, 200) })
            {
                bool active = timeline.ZoomPercent == pct;
                btn.BackColor = active ? Theme.AccentLight : Theme.Surface;
                btn.ForeColor = active ? Theme.Accent : Theme.Muted;
                btn.FlatAppearance.BorderColor = active ? Theme.Accent : Theme.Border;
            }
        }
        timeline.ZoomChanged += SyncZoomButtons;
        var tlHint = Theme.Label("拖动块体重排 · 拖动右边缘改时长 · Ctrl+滚轮缩放", 8.5f);
        tlHint.ForeColor = Theme.Muted;
        tlHint.AutoSize = false;
        tlHint.Dock = DockStyle.Fill;
        tlHint.AutoEllipsis = true;
        tlHint.TextAlign = ContentAlignment.MiddleRight;
        var zoomRow = Theme.Row(Theme.Label("缩放", 8.5f), zoom50, zoom100, zoom200);
        zoomRow.Dock = DockStyle.Left;
        ((Label)zoomRow.Controls[0]).ForeColor = Theme.Muted;
        ((Label)zoomRow.Controls[0]).Margin = new Padding(0, 4, 6, 0);
        var timelineBar = new Panel
        {
            Dock = DockStyle.Top, Height = 32, BackColor = Theme.SurfaceSubtle, Padding = new Padding(10, 4, 10, 4),
        };
        timelineBar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, timelineBar.Height - 1, timelineBar.Width, timelineBar.Height - 1);
        };
        timelineBar.Controls.Add(tlHint);
        timelineBar.Controls.Add(zoomRow);
        timelinePane.Controls.Add(timeline);
        timelinePane.Controls.Add(timelineBar);
        SyncZoomButtons();

        board.BorderStyle = BorderStyle.FixedSingle;
        board.Controls.AddRange([sequence, timelinePane, stepsView, slotBoard]);

        stepsView.Columns.Add("顺序", 56);
        stepsView.Columns.Add("动作", 120);
        stepsView.Columns.Add("内容", 435);
        stepsView.ClientSizeChanged += (_, _) =>
        {
            if (stepsView.Columns.Count == 3)
            {
                int remaining = stepsView.ClientSize.Width - stepsView.Columns[0].Width - stepsView.Columns[1].Width - 6;
                stepsView.Columns[2].Width = Math.Max(180, remaining);
            }
        };

        // Palette: cleanly grouped by category on separate rows (fixing the broken FlowBreak!)
        palette.WrapContents = true;
        palette.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        palette.Margin = Padding.Empty;
        paletteLocation.ForeColor = Theme.Muted;
        paletteLocation.Margin = new Padding(0, 2, 0, 2);
        var paletteHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 4),
        };
        paletteHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        paletteHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        paletteHeader.Controls.Add(paletteLocation, 0, 0);
        paletteHeader.Controls.Add(pinPalette, 1, 0);

        var paletteStack = Theme.Stack(new Padding(10, 8, 10, 6),
            (paletteHeader, SizeType.AutoSize, 0), (palette, SizeType.AutoSize, 0));
        paletteArea = new Panel
        {
            Dock = DockStyle.Fill, BackColor = Theme.Surface, Margin = new Padding(0, 6, 0, 2), Visible = false,
        };
        paletteArea.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawRectangle(pen, 0, 0, paletteArea.Width - 1, paletteArea.Height - 1);
        };
        paletteArea.Controls.Add(paletteStack);

        Control? lastPaletteControl = null;
        for (int c = 0; c < ActionCatalog.Categories.Count; c++)
        {
            string category = ActionCatalog.Categories[c];
            if (lastPaletteControl is not null)
                palette.SetFlowBreak(lastPaletteControl, true);
            var heading = Theme.Label(category, 8.8f, bold: true);
            heading.ForeColor = Theme.Muted;
            heading.AutoSize = false;
            heading.Size = new Size(68, 28);
            heading.TextAlign = ContentAlignment.MiddleLeft;
            heading.Margin = new Padding(0, 0, 4, 4);
            palette.Controls.Add(heading);
            lastPaletteControl = heading;
            foreach (var descriptor in ActionCatalog.Descriptors.Where(item => item.Category == category))
                lastPaletteControl = AddPaletteButton(descriptor);
        }

        // Left Sidebar (Macro Scheme + Trigger Master Switch + Search + Macro List)
        var schemeLabel = Theme.Label("宏方案", 9f, bold: true);
        schemeLabel.ForeColor = Theme.Muted;
        schemes.Dock = DockStyle.Fill;
        schemes.DrawMode = DrawMode.OwnerDrawFixed;
        schemes.ItemHeight = 22;
        schemes.DropDownWidth = 300;
        schemes.DrawItem += DrawScheme;
        schemes.MinimumSize = new Size(100, 0);
        schemes.Margin = new Padding(0, 1, 6, 0);
        var schemeRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Height = 30, Margin = Padding.Empty,
        };
        schemeRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        schemeRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        schemeRow.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        schemeRow.Controls.Add(schemes, 0, 0);
        schemeRow.Controls.Add(schemeOptions, 1, 0);

        armBanner.Controls.Add(arm);
        armBanner.Paint += (_, e) =>
        {
            using var pen = new Pen(arm.Checked ? Theme.SuccessBorder : Theme.Border);
            e.Graphics.DrawRectangle(pen, 0, 0, armBanner.Width - 1, armBanner.Height - 1);
        };
        void StyleArmBanner()
        {
            armBanner.BackColor = arm.Checked ? Theme.SuccessLight : Theme.SurfaceSubtle;
            arm.ForeColor = arm.Checked ? Theme.Success : Theme.Muted;
            arm.Font = Theme.UiFont(9.2f, bold: arm.Checked);
            armBanner.Invalidate();
        }
        StyleArmBanner();

        var macroListHeader = Theme.Label("宏库", 9f, bold: true);
        macroListHeader.ForeColor = Theme.Muted;
        macroListHeader.Margin = new Padding(0, 4, 0, 4);

        Theme.SetCueBanner(filter, "搜索宏名称或动作...");
        clearFilter.FlatAppearance.BorderColor = Theme.Border;
        clearFilter.Click += (_, _) => { filter.Clear(); filter.Focus(); };
        var searchRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 6),
        };
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        searchRow.Controls.Add(filter, 0, 0);
        searchRow.Controls.Add(clearFilter, 1, 0);

        presets.DrawMode = DrawMode.OwnerDrawFixed;
        presets.ItemHeight = 44;
        presets.DrawItem += DrawMacro;
        presets.MouseMove += (_, e) =>
        {
            int idx = presets.IndexFromPoint(e.Location);
            if (idx != hoveredPreset)
            {
                hoveredPreset = idx;
                presets.Invalidate();
            }
        };
        presets.MouseLeave += (_, _) =>
        {
            if (hoveredPreset != -1)
            {
                hoveredPreset = -1;
                presets.Invalidate();
            }
        };

        create.Dock = paste.Dock = DockStyle.Top;
        create.Margin = new Padding(0, 8, 0, 6);
        paste.Margin = Padding.Empty;
        var libraryInner = Theme.Stack(new Padding(12),
            (schemeLabel, SizeType.AutoSize, 0),
            (schemeRow, SizeType.AutoSize, 0),
            (armBanner, SizeType.Absolute, 48),
            (macroListHeader, SizeType.AutoSize, 0),
            (searchRow, SizeType.AutoSize, 0),
            (presets, SizeType.Percent, 100),
            (create, SizeType.AutoSize, 0),
            (paste, SizeType.AutoSize, 0));
        var libraryColumn = new Panel
        {
            Dock = DockStyle.Fill, BackColor = Theme.Surface, Margin = Padding.Empty,
        };
        libraryColumn.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawRectangle(pen, 0, 0, libraryColumn.Width - 1, libraryColumn.Height - 1);
        };
        libraryColumn.Controls.Add(libraryInner);

        // Editor Top Header: Row 1 (Name + State + Favorite + Primary Revert/Save/Run/Stop)
        name.Margin = new Padding(0, 2, 4, 0);
        Theme.SetCueBanner(name, "输入宏名称...");
        revert.MinimumSize = new Size(54, 30);
        revert.Padding = new Padding(7, 1, 7, 1);
        revert.Visible = false;
        stop.Margin = Padding.Empty;
        var primaryActions = Theme.Row(state, favorite, revert, save, play, stop);
        primaryActions.Margin = Padding.Empty;
        var headerRow1 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 8),
        };
        headerRow1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        headerRow1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        headerRow1.Controls.Add(name, 0, 0);
        headerRow1.Controls.Add(primaryActions, 1, 0);

        // Row 2: View Switcher + Add Action + Live Record (left) | Quick Trigger Pill + Preflight + More (right)
        add.Padding = new Padding(7, 1, 7, 1);
        add.Margin = new Padding(2, 0, 4, 0);
        record.MinimumSize = new Size(54, 30);
        record.Padding = new Padding(7, 1, 7, 1);
        record.ForeColor = Theme.Danger;
        record.FlatAppearance.BorderColor = Theme.DangerBorder;
        record.Margin = Padding.Empty;
        triggerSummary.MinimumSize = new Size(64, 30);
        triggerSummary.MaximumSize = new Size(200, 30);
        triggerSummary.Padding = new Padding(7, 1, 7, 1);
        triggerSummary.Margin = new Padding(0, 0, 4, 0);
        triggerSummary.AutoEllipsis = true;
        triggerSummary.ForeColor = Theme.Accent;
        triggerSummary.Click += (_, _) => ShowTriggerQuickMenu();
        preflight.MinimumSize = new Size(46, 30);
        preflight.Padding = new Padding(7, 1, 7, 1);
        preflight.Margin = new Padding(0, 0, 4, 0);
        options.MinimumSize = new Size(50, 30);
        options.Padding = new Padding(7, 1, 7, 1);
        options.Margin = Padding.Empty;
        var viewLeft = Theme.Row(sequenceView, timelineView, listView, slotBoardView, add, record);
        var viewRight = Theme.Row(triggerSummary, preflight, options);
        var toolbarRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty,
        };
        toolbarRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbarRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbarRow.Controls.Add(viewLeft, 0, 0);
        toolbarRow.Controls.Add(viewRight, 1, 0);
        toolbarRow.ClientSizeChanged += (_, _) =>
        {
            bool narrow = toolbarRow.ClientSize.Width < 700;
            int maxTrig = narrow ? 88 : 200;
            if (triggerSummary.MaximumSize.Width != maxTrig)
                triggerSummary.MaximumSize = new Size(maxTrig, 30);
            string addLabel = narrow ? "＋ 动作" : "＋ 添加动作";
            if (add.Text != addLabel)
                add.Text = addLabel;
            if (!recording)
            {
                string recLabel = narrow ? "⏺ 录" : "⏺ 录制";
                if (record.Text != recLabel)
                    record.Text = recLabel;
            }
        };

        // Contextual Notification Banner (OMM-style inline warning with one-click fix action)
        noticeText.AutoSize = false;
        noticeText.Dock = DockStyle.Fill;
        noticeText.AutoEllipsis = true;
        noticeText.UseMnemonic = false;
        noticeText.TextAlign = ContentAlignment.MiddleLeft;
        noticeText.Margin = new Padding(0, 0, 8, 0);
        noticeAction.MinimumSize = new Size(68, 24);
        noticeAction.Font = Theme.UiFont(8.5f, bold: true);
        noticeAction.Padding = new Padding(8, 0, 8, 0);
        noticeAction.Margin = Padding.Empty;
        noticeAction.Click += (_, _) => noticeHandler?.Invoke();
        var noticeLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, BackColor = Color.Transparent,
        };
        noticeLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        noticeLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        noticeLayout.Controls.Add(noticeText, 0, 0);
        noticeLayout.Controls.Add(noticeAction, 1, 0);
        noticeBanner.Controls.Add(noticeLayout);
        noticeBanner.Paint += (_, e) =>
        {
            Color border = noticeBanner.BackColor == Theme.DangerLight
                ? Theme.DangerBorder : Theme.WarningBorder;
            using var pen = new Pen(border);
            e.Graphics.DrawRectangle(pen, 0, 0, noticeBanner.Width - 1, noticeBanner.Height - 1);
        };

        // Inline Live Action Recorder Bar (OMM-style inline capture extended to multi-step macro recording)
        recordStatus.AutoSize = false;
        recordStatus.Dock = DockStyle.Fill;
        recordStatus.AutoEllipsis = true;
        recordStatus.ForeColor = Theme.Danger;
        recordStatus.TextAlign = ContentAlignment.MiddleLeft;
        recordStatus.Margin = Padding.Empty;
        stopRecord.MinimumSize = new Size(92, 26);
        stopRecord.Font = Theme.UiFont(8.5f, bold: true);
        cancelRecord.MinimumSize = new Size(52, 26);
        cancelRecord.Font = Theme.UiFont(8.5f);
        cancelRecord.Margin = Padding.Empty;
        var recordControls = Theme.Row(recordDelays, recordMouse, stopRecord, cancelRecord);
        recordControls.BackColor = Color.Transparent;
        var recordLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, BackColor = Color.Transparent,
        };
        recordLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        recordLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        recordLayout.Controls.Add(recordStatus, 0, 0);
        recordLayout.Controls.Add(recordControls, 1, 0);
        recordBar.Controls.Add(recordLayout);
        recordBar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.DangerBorder);
            e.Graphics.DrawRectangle(pen, 0, 0, recordBar.Width - 1, recordBar.Height - 1);
        };

        // Bottom step actions bar + summary
        totalSummary.ForeColor = Theme.Muted;
        totalSummary.AutoSize = false;
        totalSummary.Dock = DockStyle.Fill;
        totalSummary.TextAlign = ContentAlignment.MiddleRight;
        totalSummary.Margin = new Padding(8, 0, 0, 0);
        undo.Margin = new Padding(10, 0, 6, 0);
        var bottomBar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty,
        };
        bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottomBar.Controls.Add(Theme.Row(edit, copy, up, down, remove, undo, redo), 0, 0);
        bottomBar.Controls.Add(totalSummary, 1, 0);
        bottomBar.ClientSizeChanged += (_, _) => totalSummary.Visible = bottomBar.ClientSize.Width >= 660;

        var editorColumn = Theme.Stack(new Padding(14, 0, 0, 0),
            (headerRow1, SizeType.AutoSize, 0),
            (toolbarRow, SizeType.AutoSize, 0),
            (noticeBanner, SizeType.Absolute, 0),
            (recordBar, SizeType.Absolute, 0),
            (paletteArea, SizeType.Absolute, 0),
            (board, SizeType.Percent, 100),
            (inlineRow, SizeType.AutoSize, 0),
            (bottomBar, SizeType.AutoSize, 0));
        var noticeRow = editorColumn.RowStyles[2];
        var recordRow = editorColumn.RowStyles[3];
        var paletteRow = editorColumn.RowStyles[4];
        void SyncAuxBars()
        {
            noticeRow.Height = noticeBanner.Visible ? 38 : 0;
            recordRow.Height = recordBar.Visible ? 42 : 0;
        }
        noticeBanner.VisibleChanged += (_, _) => SyncAuxBars();
        recordBar.VisibleChanged += (_, _) => SyncAuxBars();
        void FitPalette()
        {
            int width = editorColumn.ClientSize.Width - editorColumn.Padding.Horizontal -
                paletteArea.Margin.Horizontal - paletteStack.Padding.Horizontal;
            int height = 0;
            if (paletteArea.Visible && width > 0)
            {
                var available = new Size(width, 0);
                int headerHeight = paletteHeader.GetPreferredSize(available).Height + paletteHeader.Margin.Vertical;
                int paletteHeight = palette.GetPreferredSize(available).Height + palette.Margin.Vertical;
                height = paletteArea.Margin.Vertical + paletteStack.Padding.Vertical + headerHeight + paletteHeight + 2;
            }
            if (paletteRow.Height != height)
                paletteRow.Height = height;
        }
        editorColumn.ClientSizeChanged += (_, _) => FitPalette();
        paletteArea.VisibleChanged += (_, _) => FitPalette();
        var columns = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1,
        };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 254));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        columns.Controls.Add(libraryColumn, 0, 0);
        columns.Controls.Add(editorColumn, 1, 0);
        Controls.Add(columns);

        // Tooltips for keyboard shortcuts & clarity
        tips.SetToolTip(save, "保存当前宏 (Ctrl+S)");
        tips.SetToolTip(revert, "还原到上次已保存状态，放弃当前未保存修改");
        tips.SetToolTip(record, "实时录制键盘按键与鼠标点击并自动折叠为动作步骤 (按 Esc 结束)");
        tips.SetToolTip(play, "向目标窗口运行当前宏");
        tips.SetToolTip(stop, "停止所有正在运行的宏 (急停 Ctrl+Alt+Q)");
        tips.SetToolTip(preflight, "检查目标窗口、路径、变量和坐标是否就绪");
        tips.SetToolTip(triggerSummary, "点击快速录入触发键、切换触发模式，或打开完整时钟与触发设置");
        tips.SetToolTip(add, "展开或收起动作面板，点击插入或直接拖放到步骤间");
        tips.SetToolTip(paste, "从剪贴板创建仅保存在内存的临时文字宏 (Ctrl+V)");
        tips.SetToolTip(edit, "编辑选中步骤 (Enter / 双击)");
        tips.SetToolTip(copy, "复制选中步骤到下一步 (Ctrl+D)");
        tips.SetToolTip(up, "将选中步骤前移一位 (Alt+↑)");
        tips.SetToolTip(down, "将选中步骤后移一位 (Alt+↓)");
        tips.SetToolTip(remove, "移除选中步骤 (Delete)");
        tips.SetToolTip(undo, "撤销步骤修改 (Ctrl+Z)");
        tips.SetToolTip(redo, "重做步骤修改 (Ctrl+Y)");

        schemeMenu.Items.Add("新建方案", null, (_, _) => CreateScheme());
        schemeMenu.Items.Add("方案代码", null, (_, _) => EditSchemeCode());
        schemeMenu.Items.Add("重命名当前方案", null, (_, _) =>
        {
            if (PromptName("重命名方案", ActiveScheme.Name) is string newName)
                RenameScheme(newName);
        });
        schemeMenu.Items.Add("删除当前方案", null, (_, _) => DeleteScheme());
        var templates = new ToolStripMenuItem("从模板新建宏");
        templates.DropDownItems.Add("循环输入", null, (_, _) => CreateTemplate("循环输入"));
        templates.DropDownItems.Add("按键与等待", null, (_, _) => CreateTemplate("按键与等待"));
        schemeMenu.Items.Add(templates);
        schemeOptions.Click += (_, _) => schemeMenu.Show(schemeOptions, new Point(0, schemeOptions.Height));
        menus.Items.Add("时钟与触发…", null, (_, _) => EditSettings());
        menus.Items.Add("全局快捷键…", null, (_, _) => ShortcutSettingsRequested?.Invoke());
        menus.Items.Add("触发器总览与按键识别…", null, (_, _) => ShowTriggerOverview());
        menus.Items.Add(new ToolStripSeparator());
        menus.Items.Add("复制宏分享码 (一键)", null, (_, _) => CopyShareCode());
        menus.Items.Add("从分享码导入宏…", null, (_, _) => ImportShareCode());
        menus.Items.Add("宏代码 (JSON)…", null, (_, _) => EditMacroCode());
        menus.Items.Add("运行记录…", null, (_, _) => LogRequested?.Invoke());
        var stopCurrent = menus.Items.Add("停止当前宏", null, (_, _) => StopCurrentRequested?.Invoke(draftId));
        menus.Opening += (_, _) => stopCurrent.Enabled = running;
        menus.Items.Add(new ToolStripSeparator());
        menus.Items.Add("插入剪贴板文字动作", null, (_, _) => InsertClipboardText(NextInsertion()));
        menus.Items.Add("复制当前宏", null, (_, _) => DuplicateMacro());
        menus.Items.Add("清除临时文字", null, (_, _) => ClearScratch());
        menus.Items.Add(new ToolStripSeparator());
        menus.Items.Add(delete);
        options.Click += (_, _) => menus.Show(options, new Point(0, options.Height));

        var editAction = stepMenu.Items.Add("编辑动作 (Enter)", null, (_, _) => EditExisting());
        stepMenu.Items.Add(new ToolStripSeparator());
        var before = stepMenu.Items.Add("在前面插入动作…", null, (_, _) => ShowPalette(selected));
        stepMenu.Items.Add("在后面插入动作…", null, (_, _) => ShowPalette(NextInsertion()));
        var quickWait = stepMenu.Items.Add("在后面插入等待 (250ms)", null, (_, _) => QuickInsertWait(NextInsertion()));
        var pasteAction = stepMenu.Items.Add("在后面插入剪贴板文字", null, (_, _) => InsertClipboardText(NextInsertion()));
        stepMenu.Items.Add(new ToolStripSeparator());
        var moveUpAction = stepMenu.Items.Add("上移 (Alt+↑)", null, (_, _) => MoveStep(selected, selected - 1));
        var moveDownAction = stepMenu.Items.Add("下移 (Alt+↓)", null, (_, _) => MoveStep(selected, selected + 1));
        var copyAction = stepMenu.Items.Add("复制步骤 (Ctrl+D)", null, (_, _) => CopyStep());
        var deleteAction = stepMenu.Items.Add("移除步骤 (Del)", null, (_, _) => Remove());
        stepMenu.Opening += (_, _) =>
        {
            bool has = selected >= 0;
            editAction.Enabled = before.Enabled = copyAction.Enabled = deleteAction.Enabled = pasteAction.Enabled = has;
            moveUpAction.Enabled = selected > 0;
            moveDownAction.Enabled = has && selected < steps.Count - 1;
            quickWait.Enabled = !running;
        };
        sequence.ContextMenuStrip = stepMenu;
        timeline.ContextMenuStrip = stepMenu;
        stepsView.ContextMenuStrip = stepMenu;

        name.TextChanged += (_, _) => MarkDirty();
        favorite.CheckedChanged += (_, _) => MarkDirty();
        schemes.SelectedIndexChanged += (_, _) => SwitchScheme();
        presets.SelectedIndexChanged += (_, _) => ChangePreset();

        var runPreset = presetMenu.Items.Add("运行此宏", null, (_, _) => PlayRequested?.Invoke());
        var configTrigger = presetMenu.Items.Add("时钟与触发…", null, (_, _) => EditSettings());
        var toggleTrigger = presetMenu.Items.Add("停用宏触发器", null, (_, _) => ToggleTrigger());
        presetMenu.Items.Add(new ToolStripSeparator());
        var dupPreset = presetMenu.Items.Add("复制宏", null, (_, _) => DuplicateMacro());
        var delPreset = presetMenu.Items.Add("删除宏", null, (_, _) => Delete());
        presetMenu.Opening += (_, args) =>
        {
            if (presets.SelectedItem is not MacroRecipe recipe || recipe.Id != activeId)
                args.Cancel = true;
            else
            {
                toggleTrigger.Text = recipe.Enabled ? "停用宏触发器" : "启用宏触发器";
                runPreset.Enabled = !running && steps.Count > 0;
            }
        };
        presets.MouseDown += (_, args) =>
        {
            if (args.Button == MouseButtons.Right && presets.IndexFromPoint(args.Location) is int index && index >= 0)
                presets.SelectedIndex = index;
        };
        presets.ContextMenuStrip = presetMenu;
        filter.TextChanged += (_, _) =>
        {
            clearFilter.Visible = filter.TextLength > 0;
            PopulatePresets();
        };
        arm.CheckedChanged += (_, _) =>
        {
            StyleArmBanner();
            UpdateNoticeBanner();
            WorkspaceChanged?.Invoke();
        };
        paste.Click += (_, _) => PasteClipboard();
        save.Click += (_, _) => Save();
        revert.Click += (_, _) => RevertDraft();
        record.Click += (_, _) =>
        {
            if (recording)
                StopRecording(commit: true);
            else
                StartRecording();
        };
        stopRecord.Click += (_, _) => StopRecording(commit: true);
        cancelRecord.Click += (_, _) => StopRecording(commit: false);
        recordTimer.Tick += (_, _) => TickRecording();
        delete.Click += (_, _) => Delete();
        create.Click += (_, _) =>
        {
            if (ConfirmDiscard())
            {
                LoadDraft(null);
                name.Focus();
            }
        };
        play.Click += (_, _) =>
        {
            ApplyInline();
            PlayRequested?.Invoke();
        };
        stop.Click += (_, _) => StopRequested?.Invoke();
        preflight.Click += (_, _) => PreflightRequested?.Invoke();
        edit.Click += (_, _) =>
        {
            if (selected >= 0)
                EditStep(selected, steps[selected].Kind, selected);
        };
        copy.Click += (_, _) => CopyStep();
        up.Click += (_, _) => MoveStep(selected, selected - 1);
        down.Click += (_, _) => MoveStep(selected, selected + 1);
        remove.Click += (_, _) => Remove();
        undo.Click += (_, _) => RestoreHistory(redo: false);
        redo.Click += (_, _) => RestoreHistory(redo: true);
        applyInline.Click += (_, _) => ApplyInline();
        inlineValue.Leave += (_, _) => ApplyInline();
        inlineValue.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                ApplyInline();
                e.SuppressKeyPress = true;
            }
        };
        add.Click += (_, _) =>
        {
            if (paletteArea.Visible)
                paletteArea.Hide();
            else
                ShowPalette(NextInsertion());
        };
        sequenceView.CheckedChanged += (_, _) => ChangeView();
        timelineView.CheckedChanged += (_, _) => ChangeView();
        listView.CheckedChanged += (_, _) => ChangeView();
        slotBoardView.CheckedChanged += (_, _) => ChangeView();
        sequenceView.Checked = true;
        slotBoard.SelectMacroRequested += SelectMacroById;
        slotBoard.BindCurrentToButtonRequested += BindCurrentToButton;
        slotBoard.BindCurrentToBindingRequested += BindCurrentToBinding;
        slotBoard.UnbindMacroRequested += UnbindMacroById;
        slotBoard.ToggleMacroEnabledRequested += ToggleMacroEnabledById;
        slotBoard.GShiftTriggerChanged += next => SetGShiftTrigger(next);
        slotBoard.StatusChanged += msg => StatusChanged?.Invoke(msg);
        sequence.Selected += Select;
        sequence.EditRequested += EditSelectedStep;
        sequence.PaletteRequested += ShowPalette;
        sequence.AddRequested += AddStep;
        sequence.MoveRequested += MoveStep;
        timeline.Selected += Select;
        timeline.EditRequested += EditSelectedStep;
        timeline.AddRequested += AddStep;
        timeline.MoveRequested += MoveStep;
        timeline.ResizeRequested += ResizeStep;
        stepsView.SelectedIndexChanged += (_, _) =>
        {
            if (!loading && stepsView.SelectedIndices.Count == 1)
                Select(stepsView.SelectedIndices[0]);
        };
        stepsView.DoubleClick += (_, _) => EditExisting();
        stepsView.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && selected >= 0)
            {
                EditExisting();
                e.SuppressKeyPress = true;
            }
        };
        PopulateSchemes();
        PopulatePresets();
        LoadDraft(ActiveScheme.Macros.FirstOrDefault());
    }

    private Control AddPaletteButton(ActionDescriptor descriptor)
    {
        var kind = descriptor.Kind;
        var item = Theme.Button(descriptor.Name);
        item.MinimumSize = new Size(64, 28);
        item.Padding = new Padding(8, 0, 8, 0);
        item.Margin = new Padding(0, 0, 6, 4);
        tips.SetToolTip(item, descriptor.Description + "（点击插入，或直接拖到步骤间）");
        Point? origin = null;
        bool dragged = false;
        item.MouseDown += (_, e) =>
        {
            origin = e.Button == MouseButtons.Left ? e.Location : null;
            dragged = false;
        };
        item.MouseMove += (_, e) =>
        {
            if (origin is Point start && e.Button == MouseButtons.Left &&
                Math.Abs(e.X - start.X) + Math.Abs(e.Y - start.Y) >= 8)
            {
                origin = null;
                dragged = true;
                item.DoDragDrop(kind, DragDropEffects.Copy);
            }
        };
        item.MouseUp += (_, _) => origin = null;
        item.Click += (_, _) =>
        {
            if (!dragged)
                AddStep(kind, paletteIndex);
            dragged = false;
        };
        palette.Controls.Add(item);
        return item;
    }

    private void DrawMacro(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= presets.Items.Count)
            return;
        bool selectedItem = (e.State & DrawItemState.Selected) != 0;
        bool hovered = !selectedItem && e.Index == hoveredPreset;
        using var fill = new SolidBrush(selectedItem ? Theme.AccentLight : hovered ? Theme.SurfaceSubtle : Theme.Surface);
        e.Graphics.FillRectangle(fill, e.Bounds);
        if (selectedItem)
        {
            using var bar = new SolidBrush(Theme.Accent);
            e.Graphics.FillRectangle(bar, e.Bounds.Left, e.Bounds.Top + 6, 3, e.Bounds.Height - 12);
        }

        var macro = presets.Items[e.Index] as MacroRecipe;
        bool marked = macro?.Enabled == true && runningIds.Contains(macro.Id);
        string label = MacroLabel(macro, marked);
        var topRect = new Rectangle(e.Bounds.Left + 10, e.Bounds.Top + 4, e.Bounds.Width - 18, 20);
        var subRect = new Rectangle(e.Bounds.Left + 10, e.Bounds.Top + 23, e.Bounds.Width - 18, 17);
        if (marked)
        {
            using var dot = new SolidBrush(Theme.Success);
            e.Graphics.FillEllipse(dot, topRect.Left, topRect.Top + 6, 7, 7);
            topRect.X += 11;
            topRect.Width -= 11;
            label = label.Substring(2);
        }
        using var nameFont = Theme.UiFont(9.2f, bold: selectedItem);
        using var subFont = Theme.UiFont(8f);
        TextRenderer.DrawText(e.Graphics, label, nameFont, topRect,
            macro?.Enabled == false ? Theme.Muted : selectedItem ? Theme.Accent : Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);

        string subtitle = macro is null
            ? "未保存的临时编辑区"
            : $"{TriggerTag(macro.Trigger)} · {macro.Steps.Count} 步" + (macro.Enabled ? "" : " · 已停用");
        TextRenderer.DrawText(e.Graphics, subtitle, subFont, subRect, Theme.Muted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);

        using var sep = new Pen(Theme.Separator);
        e.Graphics.DrawLine(sep, e.Bounds.Left + 8, e.Bounds.Bottom - 1, e.Bounds.Right - 8, e.Bounds.Bottom - 1);
        if ((e.State & DrawItemState.Focus) != 0 && presets.Focused)
            e.DrawFocusRectangle();
    }

    private static string TriggerTag(MacroTrigger? t) => t?.Kind switch
    {
        null or TriggerKind.Manual => "手动",
        TriggerKind.Shortcut => $"⌨ {TriggerBinding.From(t)}",
        TriggerKind.Key => $"{(t.GShift ? "[G] " : "")}⌨ {TriggerBinding.From(t)} ({ModeShort(t.Mode)})",
        TriggerKind.MouseButton => $"{(t.GShift ? "[G] " : "")}◈ {TriggerBinding.From(t)} ({ModeShort(t.Mode)})",
        TriggerKind.Interval => $"⏱ 每 {t.Seconds}s",
        TriggerKind.Daily => $"◷ {t.MinuteOfDay / 60:00}:{t.MinuteOfDay % 60:00}",
        TriggerKind.Foreground => $"▣ {t.TargetExe}",
        _ => "手动",
    };

    private static string ModeShort(TriggerMode mode) => mode switch
    {
        TriggerMode.Hold => "按住",
        TriggerMode.Toggle => "切换",
        _ => "按下",
    };
    internal static string MacroLabel(MacroRecipe? macro, bool running) =>
        (running && macro?.Enabled == true ? "● " : "") +
        (macro?.Favorite == true ? "★ " : "") + (macro?.Name ?? "当前草稿");

    internal MacroRecipe? Scratch { get; private set; }
    internal IReadOnlyDictionary<Guid, string> RunProgress => progresses;
    internal string DetailText => detail.Text;
    internal IReadOnlyList<MacroRecipe> ArmedRecipes => ActiveScheme.Macros.Where(macro => macro.Enabled).ToArray();
    internal MacroTrigger? ActiveGShiftTrigger => ActiveScheme.GShiftTrigger;
    internal string? TriggerConflict => MacroTrigger.ValidateTriggers(ActiveScheme.Macros, ActiveScheme.GShiftTrigger);
    internal IReadOnlyList<MacroScheme> SavedSchemes => workspace.Schemes;
    internal MacroWorkspace SavedWorkspace => workspace;
    internal bool LoadFailed => storage.ReadFailed;
    internal void SetTriggersArmed(bool value) => arm.Checked = value;
    internal bool TriggersArmed => arm.Checked;
    internal bool EditingText => name.Focused || filter.Focused || inlineValue.ContainsFocus;
    internal MacroRecipe Current => new()
    {
        Id = draftId, Name = name.Text.Trim().Length == 0 ? "未命名宏" : name.Text.Trim(),
        Steps = steps.ToList(), Timing = clock, Trigger = trigger, AllowProgram = allowProgram,
        Favorite = favorite.Checked, LockTarget = lockTarget, Enabled = triggerEnabled,
    };
    private MacroScheme ActiveScheme => workspace.Schemes.First(scheme => scheme.Id == workspace.ActiveScheme);

    internal void ApplyImportedData(MacroWorkspace updated)
    {
        workspace = updated;
        PopulateSchemes();
        PopulatePresets();
        loading = true;
        UpdateSelection();
        loading = false;
        if (arm.Checked)
            arm.Checked = false;
        else
            WorkspaceChanged?.Invoke();
    }
    private string Unit => clock?.Unit ?? "ms";

    internal void SetRunning(IReadOnlyCollection<Guid> ids)
    {
        bool membershipChanged = runningIds.Count != ids.Count || runningIds.Any(id => !ids.Contains(id));
        runningIds = ids;
        foreach (Guid id in progresses.Keys.Where(id => !ids.Contains(id)).ToArray())
            progresses.Remove(id);
        if (!running)
        {
            timeline.SetPlaying(-1);
            sequence.SetPlaying(-1);
        }
        if (membershipChanged)
        {
            presets.Invalidate();
            RefreshSlotBoard();
        }
        RefreshButtons();
    }

    internal void SetProgress(Guid id, int step, string message)
    {
        progresses[id] = message;
        if (id == draftId)
        {
            timeline.SetPlaying(step);
            sequence.SetPlaying(step);
        }
        RefreshButtons();
    }

    internal void PasteClipboard()
    {
        if (running)
        {
            StatusChanged?.Invoke("宏正在运行，暂不能替换草稿。");
            return;
        }
        if (ReadClipboardText() is not string text || !ConfirmDiscard())
            return;

        var draft = new MacroRecipe { Name = "临时输入", Steps = [new MacroStep { Kind = ActionKind.Text, Text = text }] };
        LoadDraft(draft, scratch: true);
        Scratch = draft;
        StatusChanged?.Invoke("已添加临时文字动作。");
    }

    internal bool InsertClipboardText(int index)
    {
        if (running)
        {
            StatusChanged?.Invoke("宏正在运行，暂不能修改动作。");
            return false;
        }
        if (ReadClipboardText() is not string text)
            return false;

        index = Math.Max(0, Math.Min(index, steps.Count));
        RememberSteps();
        steps.Insert(index, new MacroStep { Kind = ActionKind.Text, Text = text });
        FinishEdit(index, updateScratch: false);
        StatusChanged?.Invoke($"已插入 {text.Length} 个字符。");
        return true;
    }

    private string? ReadClipboardText()
    {
        try
        {
            string text = readClipboard();
            if (text.Length != 0)
                return text;
            StatusChanged?.Invoke("剪贴板没有文字。");
        }
        catch (ExternalException)
        {
            StatusChanged?.Invoke("暂时无法读取剪贴板，请重试。");
        }
        return null;
    }

    internal bool ConfirmDiscard() => !dirty || MessageBox.Show(this, "放弃未保存的修改？", "宏工作台",
        MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    internal bool HandleEditorKey(Keys keys)
    {
        if (keys == (Keys.Control | Keys.S))
        {
            Save();
            return true;
        }
        if (EditingText)
            return false;

        switch (keys)
        {
            case Keys.Alt | Keys.Up when selected >= 0:
                if (selected > 0)
                    MoveStep(selected, selected - 1);
                return true;
            case Keys.Alt | Keys.Down when selected >= 0:
                if (selected < steps.Count - 1)
                    MoveStep(selected, selected + 1);
                return true;
            case Keys.Control | Keys.Z:
                RestoreHistory(redo: false);
                return true;
            case Keys.Control | Keys.Y:
                RestoreHistory(redo: true);
                return true;
            case Keys.Control | Keys.D when selected >= 0:
                CopyStep();
                return true;
            case Keys.Delete when board.ContainsFocus && selected >= 0:
                Remove();
                return true;
            default:
                return false;
        }
    }

    private static ComboBox Picker(string title) => new()
    {
        Width = 125, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = title,
    };

    private static RadioButton ViewOption(string title)
    {
        var option = new RadioButton
        {
            Appearance = Appearance.Button, AutoSize = true, Text = title, TextAlign = ContentAlignment.MiddleCenter,
            MinimumSize = new Size(40, 30), Padding = new Padding(3, 0, 3, 0), Margin = new Padding(0, 0, 2, 0), FlatStyle = FlatStyle.Flat,
            Font = Theme.UiFont(8.9f),
            BackColor = Theme.Surface, ForeColor = Theme.Muted, Cursor = Cursors.Hand, UseVisualStyleBackColor = false,
        };
        option.FlatAppearance.BorderColor = Theme.Border;
        option.FlatAppearance.CheckedBackColor = Theme.AccentLight;
        option.CheckedChanged += (_, _) =>
        {
            option.ForeColor = option.Checked ? Theme.Accent : Theme.Muted;
            option.FlatAppearance.BorderColor = option.Checked ? Theme.AccentBorder : Theme.Border;
        };
        return option;
    }

    private void ChangeView()
    {
        sequence.Visible = sequenceView.Checked;
        timelinePane.Visible = timelineView.Checked;
        stepsView.Visible = listView.Checked;
        slotBoard.Visible = slotBoardView.Checked;
        if (slotBoard.Visible)
            RefreshSlotBoard();
        if (stepsView.Visible && selected >= 0)
            stepsView.Items[selected].EnsureVisible();
    }

    private void RefreshSlotBoard()
    {
        slotBoard.UpdateState(ActiveScheme.Macros, ActiveScheme.GShiftTrigger, activeId, runningIds);
    }

    internal bool SetGShiftTrigger(MacroTrigger? next)
    {
        if (next is not null && !next.IsValidGShiftKey())
        {
            StatusChanged?.Invoke("无效的 G-Shift 切换键（请选择单键、鼠标键或 G502 按钮，不能使用组合键或滚轮）。");
            return false;
        }
        var current = ActiveScheme;
        var updatedScheme = new MacroScheme
        {
            Id = current.Id,
            Name = current.Name,
            Macros = current.Macros,
            GShiftTrigger = next,
        };
        var updated = new MacroWorkspace
        {
            ActiveScheme = updatedScheme.Id,
            Schemes = workspace.Schemes.Select(s => s.Id == updatedScheme.Id ? updatedScheme : s).ToList(),
        };
        if (!Store(updated))
            return false;
        RefreshSlotBoard();
        UpdateNoticeBanner();
        if (next is null)
            StatusChanged?.Invoke("已清除当前方案的 G-Shift 切换键。");
        else
            StatusChanged?.Invoke(TriggerConflict ?? $"已将当前方案的 G-Shift 切换键设为「{TriggerBinding.From(next)}」。");
        return true;
    }

    private void SelectMacroById(Guid id)
    {
        if (ActiveScheme.Macros.Find(macro => macro.Id == id) is not MacroRecipe recipe ||
            (activeId == id && !temporary) || !ConfirmDiscard())
            return;
        if (!MatchesFilter(recipe, filter.Text.Trim()))
            filter.Clear();
        LoadDraft(recipe);
    }

    private void BindCurrentToButton(TriggerButton button, bool gShiftLayer)
    {
        BindCurrentToBinding(new TriggerBinding(Keys.None, button: button), gShiftLayer);
    }

    private void BindCurrentToBinding(TriggerBinding binding, bool gShiftLayer)
    {
        var next = binding.ToTrigger();
        if (next.IsInputBinding)
        {
            if (trigger is { IsInputBinding: true })
            {
                next.Mode = binding.IsPulse ? TriggerMode.Press : trigger.Mode;
                next.TargetExe = trigger.TargetExe;
            }
            next.GShift = gShiftLayer;
        }
        trigger = next;
        triggerEnabled = true;
        MarkDirty();
        if (activeId.HasValue && steps.Count > 0 && !string.IsNullOrWhiteSpace(name.Text))
            Save();
        else
            StatusChanged?.Invoke($"已绑定当前宏到「{binding}」{(next.GShift ? "（G-Shift 层）" : "")}，点击保存生效。");
    }

    private void UnbindMacroById(Guid id)
    {
        var macros = ActiveScheme.Macros.ToList();
        int idx = macros.FindIndex(m => m.Id == id);
        if (idx < 0)
            return;
        macros[idx].Trigger = new MacroTrigger { Kind = TriggerKind.Manual };
        if (!SaveMacros(macros))
            return;
        if (activeId == id)
        {
            savedTrigger = trigger = macros[idx].Trigger;
            UpdateState();
        }
        RefreshSlotBoard();
        StatusChanged?.Invoke($"已解除「{macros[idx].Name}」的触发绑定。");
    }

    private void ToggleMacroEnabledById(Guid id)
    {
        var macros = ActiveScheme.Macros.ToList();
        int idx = macros.FindIndex(m => m.Id == id);
        if (idx < 0)
            return;
        macros[idx].Enabled = !macros[idx].Enabled;
        if (!SaveMacros(macros))
            return;
        if (activeId == id)
        {
            savedTriggerEnabled = triggerEnabled = macros[idx].Enabled;
            UpdateState();
        }
        RefreshSlotBoard();
        StatusChanged?.Invoke(TriggerConflict ?? (macros[idx].Enabled ? $"已启用「{macros[idx].Name}」触发器。" : $"已停用「{macros[idx].Name}」触发器。"));
    }

    private void ClearScratch()
    {
        Scratch = null;
        if (temporary)
            LoadDraft(null);
        StatusChanged?.Invoke("已清除临时文字。");
    }

    private int NextInsertion() => selected >= 0 ? selected + 1 : steps.Count;

    private void ShowPalette(int index)
    {
        paletteIndex = Math.Min(steps.Count, Math.Max(0, index));
        paletteLocation.Text = paletteIndex == steps.Count ? "追加到末尾，也可把动作拖到中间" :
            $"在第 {paletteIndex + 1} 步前插入，也可拖到其他位置";
        paletteArea.Show();
        palette.SelectNextControl(null, true, true, true, false);
    }

    private void MarkDirty(bool updateScratch = true)
    {
        if (!loading)
        {
            dirty = name.Text != savedName || !ReferenceEquals(clock, savedClock) ||
                !ReferenceEquals(trigger, savedTrigger) || triggerEnabled != savedTriggerEnabled || allowProgram != savedAllowProgram ||
                favorite.Checked != savedFavorite || lockTarget != savedLockTarget || !steps.SequenceEqual(savedSteps);
            if (temporary && updateScratch)
                Scratch = steps.Count == 1 && steps[0].Kind == ActionKind.Text &&
                    !string.IsNullOrEmpty(steps[0].Text) ? new MacroRecipe { Id = draftId, Name = "临时输入", Steps = [steps[0]] } : null;
            UpdateState();
            RefreshButtons();
        }
    }

    private void UpdateState()
    {
        if (storage.ReadFailed)
        {
            state.Text = storage.ReadError ?? "读取失败，原文件已保留";
            state.ForeColor = Theme.Danger;
            state.BackColor = Theme.DangerLight;
        }
        else if (dirty)
        {
            state.Text = "有未保存的修改";
            state.ForeColor = Theme.Warning;
            state.BackColor = Theme.WarningLight;
        }
        else if (temporary)
        {
            state.Text = "临时输入 · 仅内存";
            state.ForeColor = Theme.Accent;
            state.BackColor = Theme.AccentLight;
        }
        else if (activeId.HasValue)
        {
            state.Text = "已保存";
            state.ForeColor = Theme.Success;
            state.BackColor = Theme.SuccessLight;
        }
        else
        {
            state.Text = "新建宏";
            state.ForeColor = Theme.Muted;
            state.BackColor = Theme.SurfaceSubtle;
        }
        UpdateTriggerSummary();
        UpdateNoticeBanner();
    }

    private void UpdateTriggerSummary()
    {
        string trig = TriggerTag(trigger);
        if (trigger is { Kind: not TriggerKind.Manual } && !triggerEnabled)
            trig += " (已停用)";
        string clk = clock?.Kind switch
        {
            ClockKind.Frames => $"{clock.Rate:0.##} FPS",
            ClockKind.Ticks => $"{clock.Rate:0.##} t/s",
            ClockKind.CounterFile => "外部计数",
            _ => "ms",
        };
        string lockText = lockTarget ? " · 锁窗" : "";
        triggerSummary.Text = $"{trig} · {clk}{lockText} ▾";
    }

    private void UpdateNoticeBanner()
    {
        if (recording)
        {
            noticeBanner.Visible = false;
            return;
        }
        if (TriggerConflict is string conflict)
        {
            noticeBanner.BackColor = Theme.DangerLight;
            noticeText.ForeColor = Theme.Danger;
            noticeText.Text = $"⚠ {conflict}";
            noticeAction.Text = "查看冲突";
            noticeAction.ForeColor = Theme.Danger;
            noticeAction.BackColor = Theme.Surface;
            noticeAction.FlatAppearance.BorderColor = Theme.DangerBorder;
            noticeHandler = ShowTriggerOverview;
            noticeBanner.Visible = true;
            noticeBanner.Invalidate();
            return;
        }
        if (trigger is { IsInputBinding: true, GShift: true } && triggerEnabled && ActiveScheme.GShiftTrigger is null)
        {
            noticeBanner.BackColor = Theme.WarningLight;
            noticeText.ForeColor = Theme.Warning;
            noticeText.Text = "此宏位于 G-Shift 层，但当前方案尚未设置 G-Shift 切换键。";
            noticeAction.Text = "设置 G-Shift 键";
            noticeAction.ForeColor = Theme.Warning;
            noticeAction.BackColor = Theme.Surface;
            noticeAction.FlatAppearance.BorderColor = Theme.WarningBorder;
            noticeHandler = () => slotBoard.CaptureGShiftKey();
            noticeBanner.Visible = true;
            noticeBanner.Invalidate();
            return;
        }
        if (trigger is { Kind: not TriggerKind.Manual } && triggerEnabled && !arm.Checked)
        {
            noticeBanner.BackColor = Theme.WarningLight;
            noticeText.ForeColor = Theme.Warning;
            noticeText.Text = "此宏已配置触发器，但左侧「启用全部触发器」总开关未开启。";
            noticeAction.Text = "立即启用";
            noticeAction.ForeColor = Theme.Warning;
            noticeAction.BackColor = Theme.Surface;
            noticeAction.FlatAppearance.BorderColor = Theme.WarningBorder;
            noticeHandler = () => arm.Checked = true;
            noticeBanner.Visible = true;
            noticeBanner.Invalidate();
            return;
        }
        noticeBanner.Visible = false;
    }

    private void ShowTriggerQuickMenu()
    {
        triggerQuickMenu.Items.Clear();
        triggerQuickMenu.Items.Add("⏺ 直接录入触发键…", null, (_, _) => QuickCaptureTrigger());

        if (trigger is { IsInputBinding: true } rawTrig)
        {
            bool pulse = TriggerBinding.From(rawTrig).IsPulse;
            var modeMenu = new ToolStripMenuItem("触发模式");
            foreach (var (label, m) in new[]
            {
                ("按下启动 (Press)", TriggerMode.Press),
                ("按住运行 (Hold)", TriggerMode.Hold),
                ("按下切换 (Toggle)", TriggerMode.Toggle),
            })
            {
                var modeCopy = m;
                var item = new ToolStripMenuItem(label, null, (_, _) => SetQuickTriggerMode(modeCopy))
                {
                    Checked = rawTrig.Mode == m,
                    Enabled = !pulse || m == TriggerMode.Press,
                };
                modeMenu.DropDownItems.Add(item);
            }
            triggerQuickMenu.Items.Add(modeMenu);
            var gShiftToggle = new ToolStripMenuItem("G-Shift 层触发（按住 G-Shift 键生效）", null, (_, _) => ToggleQuickGShift())
            {
                Checked = rawTrig.GShift,
            };
            triggerQuickMenu.Items.Add(gShiftToggle);
        }

        if (trigger is { Kind: not TriggerKind.Manual })
        {
            triggerQuickMenu.Items.Add(triggerEnabled ? "停用此宏触发器" : "启用此宏触发器", null, (_, _) =>
            {
                triggerEnabled = !triggerEnabled;
                MarkDirty();
                StatusChanged?.Invoke(triggerEnabled ? "已标记为启用此宏触发器，记得保存。" : "已标记为停用此宏触发器，记得保存。");
            });
            triggerQuickMenu.Items.Add("清除触发器（改为手动）", null, (_, _) =>
            {
                trigger = new MacroTrigger { Kind = TriggerKind.Manual };
                MarkDirty();
                StatusChanged?.Invoke("已切换为手动触发。");
            });
        }

        triggerQuickMenu.Items.Add(new ToolStripSeparator());
        string gShiftLabel = ActiveScheme.GShiftTrigger is { IsInputBinding: true } gs
            ? $"修改方案 G-Shift 键（当前：{TriggerBinding.From(gs)}）…"
            : "设置方案 G-Shift 切换键…";
        triggerQuickMenu.Items.Add(gShiftLabel, null, (_, _) => slotBoard.CaptureGShiftKey());
        triggerQuickMenu.Items.Add("打开可视化键位板", null, (_, _) => slotBoardView.Checked = true);
        triggerQuickMenu.Items.Add("◎ 触发器总览与按键识别…", null, (_, _) => ShowTriggerOverview());
        triggerQuickMenu.Items.Add("时钟与高级触发设置…", null, (_, _) => EditSettings());
        triggerQuickMenu.Show(triggerSummary, new Point(0, triggerSummary.Height));
    }

    private void ToggleQuickGShift()
    {
        if (trigger is not { IsInputBinding: true })
            return;
        var clone = TriggerBinding.From(trigger).ToTrigger();
        clone.Mode = trigger.Mode;
        clone.TargetExe = trigger.TargetExe;
        clone.GShift = !trigger.GShift;
        trigger = clone;
        MarkDirty();
        StatusChanged?.Invoke(clone.GShift ? "已将此宏移至 G-Shift 层触发。" : "已将此宏移回常规层触发。");
    }

    private void QuickCaptureTrigger()
    {
        using var dialog = new TriggerCaptureDialog();
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result is not TriggerBinding binding)
            return;
        var next = binding.ToTrigger();
        if (next.IsInputBinding && trigger is { IsInputBinding: true })
        {
            next.Mode = binding.IsPulse ? TriggerMode.Press : trigger.Mode;
            next.TargetExe = trigger.TargetExe;
            next.GShift = trigger.GShift;
        }
        trigger = next;
        triggerEnabled = true;
        MarkDirty();
        StatusChanged?.Invoke($"已绑定触发键「{binding}」，按 Ctrl+S 保存生效。");
    }

    private void SetQuickTriggerMode(TriggerMode mode)
    {
        if (trigger is not { IsInputBinding: true })
            return;
        var clone = TriggerBinding.From(trigger).ToTrigger();
        clone.Mode = mode;
        clone.TargetExe = trigger.TargetExe;
        clone.GShift = trigger.GShift;
        trigger = clone;
        MarkDirty();
        StatusChanged?.Invoke($"已切换触发模式为「{ModeShort(mode)}」。");
    }

    internal bool RevertDraft()
    {
        if (!dirty || recording)
            return false;
        loading = true;
        name.Text = savedName;
        steps = savedSteps.ToList();
        clock = savedClock;
        trigger = savedTrigger;
        triggerEnabled = savedTriggerEnabled;
        allowProgram = savedAllowProgram;
        favorite.Checked = savedFavorite;
        lockTarget = savedLockTarget;
        undoSteps.Clear();
        redoSteps.Clear();
        loading = false;
        dirty = false;
        UpdateState();
        RefreshSteps(steps.Count > 0 ? 0 : -1);
        StatusChanged?.Invoke("已还原到上次保存状态。");
        return true;
    }

    private void StartRecording()
    {
        if (recording || running)
            return;
        armedBeforeRecord = arm.Checked;
        if (armedBeforeRecord)
            arm.Checked = false;
        activeRecorder = new MacroRecorder(new MacroRecordOptions
        {
            RecordDelays = recordDelays.Checked,
            IncludeMouse = recordMouse.Checked,
        });
        recordClock.Restart();
        recordHooks = new TriggerHooks(() => false, (_, _) => { }, capture: OnRecordInput);
        if (!recordHooks.Install())
        {
            recordHooks.Dispose();
            recordHooks = null;
            activeRecorder = null;
            if (armedBeforeRecord)
                arm.Checked = true;
            StatusChanged?.Invoke("Windows 未能开启键鼠录制钩子，请检查权限后重试。");
            return;
        }
        recording = true;
        record.Text = "■ 结束录制";
        recordStatus.Text = "⬤ 正在录制… 按下键盘或鼠标操作，按 Esc 结束";
        recordBar.Visible = true;
        UpdateNoticeBanner();
        RefreshButtons();
        recordTimer.Start();
    }

    private bool OnRecordInput(TriggerHooks.TriggerEvent input, Point? point)
    {
        if (!recording || activeRecorder is null)
            return false;
        // Ignore mouse clicks on the recorder control bar itself so Stop/Cancel clicks are never recorded.
        if (input.Kind == TriggerKind.MouseButton && point is Point pt &&
            recordBar.Visible && recordBar.RectangleToScreen(recordBar.ClientRectangle).Contains(pt))
            return false;
        if (input.Kind == TriggerKind.MouseButton && point is Point pt2 &&
            record.RectangleToScreen(record.ClientRectangle).Contains(pt2))
            return false;
        activeRecorder.Record(input, point, recordClock.ElapsedMilliseconds);
        // Never swallow physical input while recording so the user can interact with target apps naturally,
        // except swallow the Esc stop key itself so it does not cancel anything in the active window.
        return activeRecorder.StopRequested;
    }

    private void TickRecording()
    {
        if (!recording || activeRecorder is null)
            return;
        if (activeRecorder.StopRequested)
        {
            StopRecording(commit: true);
            return;
        }
        recordStatus.Text = $"⬤ 正在录制… 已捕获 {activeRecorder.RawEventCount} 个事件 · 按 Esc 或点「停止并插入」结束";
    }

    private void StopRecording(bool commit)
    {
        if (!recording)
            return;
        recording = false;
        recordTimer.Stop();
        recordHooks?.Dispose();
        recordHooks = null;
        var recorder = activeRecorder;
        activeRecorder = null;
        recordBar.Visible = false;
        record.Text = "⏺ 录制";

        if (commit && recorder is not null)
        {
            var recorded = recorder.BuildSteps();
            if (recorded.Count > 0)
            {
                int insertAt = NextInsertion();
                RememberSteps();
                steps.InsertRange(insertAt, recorded);
                FinishEdit(insertAt + recorded.Count - 1);
                StatusChanged?.Invoke($"已录制并插入 {recorded.Count} 个动作步骤。");
            }
            else
            {
                StatusChanged?.Invoke("录制已结束，未捕获到有效动作。");
            }
        }
        else
        {
            StatusChanged?.Invoke("已取消动作录制。");
        }

        if (armedBeforeRecord && !arm.Checked)
            arm.Checked = true;
        armedBeforeRecord = false;
        UpdateNoticeBanner();
        RefreshButtons();
    }

    private void CopyShareCode()
    {
        ApplyInline();
        var recipe = Current;
        if (recipe.Steps.Count == 0)
        {
            StatusChanged?.Invoke("当前宏没有步骤，无法生成分享码。");
            return;
        }
        try
        {
            string code = MacroShareCode.Encode(recipe);
            Clipboard.SetText(code, TextDataFormat.UnicodeText);
            StatusChanged?.Invoke($"已复制宏分享码（{code.Length} 字符），可直接粘贴导入。");
        }
        catch (Exception error) when (error is ExternalException or FormatException)
        {
            StatusChanged?.Invoke($"生成或复制分享码失败：{error.Message}");
        }
    }

    private void ImportShareCode()
    {
        string initial = "";
        try
        {
            string clip = readClipboard();
            if (clip.TrimStart().StartsWith(MacroShareCode.Prefix, StringComparison.OrdinalIgnoreCase))
                initial = clip.Trim();
        }
        catch (ExternalException) { }

        using var dialog = new Form
        {
            Text = "从分享码导入宏", ClientSize = new Size(520, 156), Font = Font,
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, BackColor = Theme.Surface,
        };
        var hint = Theme.Label("粘贴以 ITB1: 开头的宏分享码（或完整单宏 JSON）：", 9f);
        hint.ForeColor = Theme.Muted;
        var input = new TextBox { Dock = DockStyle.Fill, Text = initial, AccessibleName = "宏分享码" };
        Theme.SetCueBanner(input, "ITB1:...");
        var err = Theme.Label("", 8.8f);
        err.ForeColor = Theme.Danger;
        var ok = Theme.Button("导入到编辑器", primary: true);
        var cancel = Theme.Button("取消");
        cancel.DialogResult = DialogResult.Cancel;
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        MacroRecipe? parsed = null;
        ok.Click += (_, _) =>
        {
            try
            {
                parsed = MacroShareCode.Decode(input.Text);
                dialog.DialogResult = DialogResult.OK;
            }
            catch (FormatException ex)
            {
                err.Text = ex.Message;
            }
        };
        var buttons = Theme.Row(ok, cancel);
        buttons.FlowDirection = FlowDirection.RightToLeft;
        buttons.Controls.SetChildIndex(cancel, 0);
        dialog.Controls.Add(Theme.Stack(new Padding(16),
            (hint, SizeType.AutoSize, 0),
            (input, SizeType.AutoSize, 0),
            (err, SizeType.Percent, 100),
            (buttons, SizeType.AutoSize, 0)));
        input.SelectAll();
        if (dialog.ShowDialog(this) != DialogResult.OK || parsed is null)
            return;

        loading = true;
        name.Text = parsed.Name;
        steps = parsed.Steps.ToList();
        clock = parsed.Timing;
        lockTarget = parsed.LockTarget;
        trigger = parsed.Trigger;
        triggerEnabled = parsed.Enabled;
        allowProgram = false;
        undoSteps.Clear();
        redoSteps.Clear();
        loading = false;
        FinishEdit(steps.Count > 0 ? 0 : -1);
        StatusChanged?.Invoke($"已导入宏「{parsed.Name}」（{parsed.Steps.Count} 步），请确认后保存。");
    }

    private void QuickInsertWait(int index)
    {
        if (running)
            return;
        index = Math.Max(0, Math.Min(index, steps.Count));
        RememberSteps();
        steps.Insert(index, new MacroStep { Kind = ActionKind.Wait, Milliseconds = 250 });
        FinishEdit(index);
    }

    private void RefreshButtons()
    {
        play.Enabled = !running && !recording && steps.Count > 0;
        stop.Enabled = runningIds.Count > 0;
        stop.Text = runningIds.Count > 1 ? $"全部停止（{runningIds.Count}）" : "全部停止";
        save.Enabled = !recording && steps.Count > 0 && (dirty || activeId is null);
        revert.Visible = !recording && dirty && !temporary;
        revert.Enabled = revert.Visible;
        record.Enabled = !running;
        edit.Enabled = copy.Enabled = remove.Enabled = selected >= 0;
        up.Enabled = selected > 0;
        down.Enabled = selected >= 0 && selected < steps.Count - 1;
        delete.Enabled = activeId.HasValue;
        undo.Enabled = undoSteps.Count > 0;
        redo.Enabled = redoSteps.Count > 0;
        string message = running && progresses.TryGetValue(draftId, out string progress) ? progress :
            selected < 0 ? (steps.Count == 0 ? "添加第一个动作，或按 Ctrl+V 粘贴临时文字。" : $"{steps.Count} 步 · 可拖动重排或方向键选择") :
                $"第 {selected + 1} 步 · {steps[selected].TypeName} · {Describe(steps[selected])}";
        detail.Text = runningIds.Count > 1 ? $"{runningIds.Count} 个宏运行中 · {message}" :
            runningIds.Count == 1 && !running ? $"另一个宏正在运行 · {message}" : message;
        totalSummary.Text = BuildTotalSummary();
    }

    private string BuildTotalSummary()
    {
        if (steps.Count == 0)
            return "";
        long total = 0;
        bool uncertain = false;
        foreach (var step in steps)
        {
            long est = step.EstimateMs(clock);
            if (est < 0 || step.DurationUncertain)
                uncertain = true;
            else
                total += est;
        }
        string dur = total >= 1000 ? $"{total / 1000.0:0.##} s" : $"{total} ms";
        return uncertain ? $"共 {steps.Count} 步 · 预计 {dur}+" : $"共 {steps.Count} 步 · 预计 {dur}";
    }

    private string Describe(MacroStep step) => step.Kind == ActionKind.Wait ? $"{step.Duration} {step.UnitLabel(Unit)}" : step.Description;

    private void Select(int index)
    {
        selected = index;
        if (index >= 0 && !stepsView.Items[index].Selected)
        {
            loading = true;
            stepsView.Items[index].Selected = true;
            if (listView.Checked)
                stepsView.Items[index].EnsureVisible();
            loading = false;
        }
        if (index < 0)
            stepsView.SelectedIndices.Clear();
        timeline.ShowSteps(steps, selected, Unit, clock);
        sequence.ShowSteps(steps, selected, Unit);
        ConfigureInline();
        RefreshButtons();
    }

    private void RefreshSteps(int index = -1)
    {
        loading = true;
        stepsView.BeginUpdate();
        stepsView.Items.Clear();
        for (int i = 0; i < steps.Count; i++)
            stepsView.Items.Add(new ListViewItem([(i + 1).ToString(), steps[i].TypeName, Describe(steps[i])]));
        if (index >= 0)
            stepsView.Items[index].Selected = true;
        stepsView.EndUpdate();
        loading = false;
        Select(index);
    }

    private void EditExisting()
    {
        if (selected >= 0)
            EditSelectedStep(selected);
    }

    private void EditSelectedStep(int index)
    {
        if (steps[index].Kind == ActionKind.LoopStart)
        {
            inlineValue.Focus();
            inlineValue.Select(0, inlineValue.Text.Length);
        }
        else
        {
            EditStep(index, steps[index].Kind, index);
        }
    }

    private void ConfigureInline()
    {
        if (selected < 0 || steps[selected].Kind is not (ActionKind.Wait or ActionKind.LoopStart))
        {
            inlineEditor.Hide();
            return;
        }
        var step = steps[selected];
        bool wait = step.Kind == ActionKind.Wait;
        inlineValue.Minimum = wait ? 1 : 2;
        inlineValue.Maximum = wait ? 86_400_000 : 100000;
        inlineValue.Value = wait ? step.Duration : step.Repetitions;
        // Clear any edit still pending in the spinner when switching cards.
        inlineValue.Text = inlineValue.Value.ToString();
        inlineUnit.Text = wait ? step.UnitLabel(Unit) : "次";
        waitPresets.Visible = wait && step.Unit == TimeUnit.Milliseconds;
        inlineEditor.Show();
    }

    private void ApplyInline()
    {
        if (selected < 0 || steps[selected].Kind is not (ActionKind.Wait or ActionKind.LoopStart))
            return;
        var step = steps[selected];
        int value = (int)inlineValue.Value;
        bool wait = step.Kind == ActionKind.Wait;
        if (value == (wait ? step.Duration : step.Repetitions))
            return;
        RememberSteps();
        steps[selected] = wait ? new MacroStep { Kind = ActionKind.Wait, Milliseconds = value, Unit = step.Unit } :
            new MacroStep { Kind = ActionKind.LoopStart, Repetitions = value };
        FinishEdit(selected);
    }

    private void AddStep(ActionKind kind, int index)
    {
        MacroStep? step = kind switch
        {
            ActionKind.LoopStart => new MacroStep { Kind = kind, Repetitions = 3 },
            ActionKind.LoopEnd => new MacroStep { Kind = kind },
            _ => null,
        };
        if (step is null)
        {
            EditStep(-1, kind, index);
            return;
        }
        RememberSteps();
        steps.Insert(index, step);
        FinishEdit(index);
        if (kind != ActionKind.LoopEnd)
            EditSelectedStep(index);
    }

    private void EditParallel(int index, int insertion)
    {
        var original = index >= 0 && index < steps.Count ? steps[index] : null;
        using var dialog = new ParallelGroupDialog(original, Unit);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result is not MacroStep group)
            return;
        RememberSteps();
        if (original is null)
        {
            int at = Math.Min(Math.Max(insertion, 0), steps.Count);
            steps.Insert(at, group);
            FinishEdit(at);
        }
        else
        {
            steps[index] = group;
            FinishEdit(index);
        }
    }

    private void EditStep(int index, ActionKind kind, int insertion)
    {
        if (kind == ActionKind.Parallel)
        {
            EditParallel(index, insertion);
            return;
        }
        using var dialog = new MacroStepDialog(index >= 0 ? steps[index] : null, kind, Unit);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result is not MacroStep step)
            return;
        RememberSteps();
        if (index >= 0)
            steps[index] = step;
        else
            steps.Insert(insertion, step);
        FinishEdit(insertion);
    }

    private void ResizeStep(int index, long milliseconds)
    {
        if (index < 0 || index >= steps.Count)
            return;
        var step = steps[index];
        bool byClock = step.Unit == TimeUnit.Clock && clock is { PerSecond: > 0 };
        long value = Math.Max(0, milliseconds);
        if (byClock)
            value = (long)Math.Round(value * clock!.PerSecond / 1000.0);
        MacroStep? next = step.Kind switch
        {
            ActionKind.Wait => ResizedWait(step, value, byClock),
            ActionKind.Move or ActionKind.Drag => ResizedMove(step, value, byClock),
            ActionKind.Keys or ActionKind.Click => ResizedGesture(step, value, byClock),
            _ => null,
        };
        if (next is null || next.EstimateMs(clock) == step.EstimateMs(clock))
            return;
        RememberSteps();
        steps[index] = next;
        FinishEdit(index);
    }

    private static MacroStep ResizedWait(MacroStep step, long value, bool byClock)
    {
        int size = (int)Math.Min(86_400_000, Math.Max(1, value));
        return new MacroStep
        {
            Kind = ActionKind.Wait,
            Unit = byClock ? TimeUnit.Clock : TimeUnit.Milliseconds,
            Units = byClock ? size : 0,
            Milliseconds = byClock ? 0 : size,
        };
    }

    private static MacroStep ResizedMove(MacroStep step, long value, bool byClock)
    {
        int size = (int)Math.Min(86_400_000, Math.Max(0, value));
        return new MacroStep
        {
            Kind = step.Kind,
            X = step.X, Y = step.Y, FromX = step.FromX, FromY = step.FromY, Coordinate = step.Coordinate,
            Unit = byClock ? TimeUnit.Clock : TimeUnit.Milliseconds,
            Units = byClock ? size : 0,
            Milliseconds = byClock ? 0 : size,
        };
    }

    private static MacroStep ResizedGesture(MacroStep step, long value, bool byClock)
    {
        long interval = (long)step.Interval * Math.Max(0, step.Repeat - 1);
        double holdPerRepeat = Math.Round(Math.Max(0, value - interval) / (double)step.Repeat);
        int hold = (int)Math.Min(MaxHold, holdPerRepeat);
        return new MacroStep
        {
            Kind = step.Kind,
            Key = step.Key, Modifiers = step.Modifiers, Button = step.Button,
            X = step.X, Y = step.Y, Coordinate = step.Coordinate,
            Repeat = step.Repeat, Interval = step.Interval, Hold = hold,
            Unit = byClock ? TimeUnit.Clock : TimeUnit.Milliseconds,
        };
    }

    private void MoveStep(int index, int destination)
    {
        if (index < 0 || index >= steps.Count || destination < 0 || destination >= steps.Count || index == destination)
            return;
        RememberSteps();
        var step = steps[index];
        steps.RemoveAt(index);
        steps.Insert(destination, step);
        FinishEdit(destination);
    }

    private void CopyStep()
    {
        if (selected < 0)
            return;
        RememberSteps();
        steps.Insert(selected + 1, steps[selected]);
        FinishEdit(selected + 1);
    }

    private void Remove()
    {
        if (selected < 0)
            return;
        RememberSteps();
        steps.RemoveAt(selected);
        FinishEdit(Math.Min(selected, steps.Count - 1));
    }

    private void FinishEdit(int index, bool updateScratch = true)
    {
        if (!pinPalette.Checked)
            paletteArea.Hide();
        else if (paletteArea.Visible)
        {
            paletteIndex = Math.Min(steps.Count, Math.Max(0, index + 1));
            paletteLocation.Text = paletteIndex == steps.Count ? "追加到末尾，也可把动作拖到中间" :
                $"在第 {paletteIndex + 1} 步前插入，也可拖到其他位置";
        }
        RefreshSteps(index);
        MarkDirty(updateScratch);
    }

    private void RememberSteps()
    {
        if (undoSteps.Count == 40)
            undoSteps.RemoveAt(0);
        undoSteps.Add((steps.ToList(), selected));
        redoSteps.Clear();
    }

    private void RestoreHistory(bool redo)
    {
        var source = redo ? redoSteps : undoSteps;
        var destination = redo ? undoSteps : redoSteps;
        if (source.Count == 0)
            return;
        destination.Add((steps, selected));
        var snapshot = source[source.Count - 1];
        source.RemoveAt(source.Count - 1);
        steps = snapshot.Steps;
        FinishEdit(snapshot.Selection);
    }

    internal static string SchemeLabel(MacroScheme scheme) => $"{scheme.Name} · {scheme.Macros.Count} 个宏";

    private void DrawScheme(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= schemes.Items.Count || schemes.Items[e.Index] is not MacroScheme scheme)
            return;
        bool selectedItem = (e.State & DrawItemState.Selected) != 0;
        using var fill = new SolidBrush(selectedItem ? Theme.AccentLight : Theme.Surface);
        e.Graphics.FillRectangle(fill, e.Bounds);
        var bounds = e.Bounds;
        bounds.Inflate(-3, 0);
        const TextFormatFlags format = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
        string label = SchemeLabel(scheme);
        Color foreground = selectedItem ? Theme.Accent : Theme.Text;
        if (TextRenderer.MeasureText(e.Graphics, label, schemes.Font, Size.Empty, format).Width <= bounds.Width)
            TextRenderer.DrawText(e.Graphics, label, schemes.Font, bounds, foreground, format);
        else
        {
            string count = $" · {scheme.Macros.Count} 个宏";
            int countWidth = TextRenderer.MeasureText(e.Graphics, count, schemes.Font, Size.Empty, format).Width;
            TextRenderer.DrawText(e.Graphics, scheme.Name, schemes.Font,
                new Rectangle(bounds.X, bounds.Y, Math.Max(0, bounds.Width - countWidth), bounds.Height),
                foreground, format | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(e.Graphics, count, schemes.Font, bounds, foreground, format | TextFormatFlags.Right);
        }
        e.DrawFocusRectangle();
    }

    private void PopulateSchemes()
    {
        loading = true;
        schemes.Items.Clear();
        schemes.Items.AddRange(workspace.Schemes.ToArray());
        schemes.SelectedItem = ActiveScheme;
        loading = false;
    }

    private void PopulatePresets()
    {
        loading = true;
        Guid? keep = (presets.SelectedItem as MacroRecipe)?.Id;
        string query = filter.Text.Trim();
        presets.Items.Clear();
        presets.Items.Add("当前草稿");
        presets.Items.AddRange(ActiveScheme.Macros.Where(macro => MatchesFilter(macro, query))
            .OrderByDescending(macro => macro.Favorite).ThenBy(macro => macro.Name).ToArray());
        if (keep is Guid id)
            presets.SelectedItem = presets.Items.Cast<object>().OfType<MacroRecipe>()
                .FirstOrDefault(macro => macro.Id == id);
        loading = false;
    }

    internal static bool MatchesFilter(MacroRecipe macro, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;
        return macro.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
            macro.Steps.Any(step => step.TypeName.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                step.Description.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0);
    }

    private void UpdateSelection()
    {
        presets.SelectedItem = (object?)ActiveScheme.Macros.Find(recipe => recipe.Id == activeId) ?? presets.Items[0];
    }

    private void SwitchScheme()
    {
        if (loading || schemes.SelectedItem is not MacroScheme scheme || scheme.Id == workspace.ActiveScheme)
            return;
        if (!ConfirmDiscard())
        {
            PopulateSchemes();
            return;
        }
        var updated = new MacroWorkspace { ActiveScheme = scheme.Id, Schemes = workspace.Schemes };
        if (!Store(updated))
        {
            PopulateSchemes();
            return;
        }
        PopulatePresets();
        Scratch = null;
        LoadDraft(scheme.Macros.FirstOrDefault());
        string status = $"已切换到「{scheme.Name}」· {scheme.Macros.Count} 个宏。";
        StatusChanged?.Invoke(TriggerConflict is string conflict ? status + " " + conflict : status);
    }

    private void ChangePreset()
    {
        if (loading)
            return;
        var chosen = presets.SelectedItem as MacroRecipe;
        if (chosen?.Id == activeId && !temporary)
            return;
        if (ConfirmDiscard())
            LoadDraft(chosen);
        else
        {
            loading = true;
            UpdateSelection();
            loading = false;
        }
    }

    private void LoadDraft(MacroRecipe? recipe, bool scratch = false, bool keepHistory = false)
    {
        StopRecording(commit: false);
        int selection = keepHistory ? selected : -1;
        loading = true;
        activeId = scratch ? null : recipe?.Id;
        draftId = recipe?.Id ?? Guid.NewGuid();
        timeline.SetPlaying(-1);
        sequence.SetPlaying(-1);
        temporary = scratch;
        name.Text = recipe?.Name ?? "";
        steps = recipe?.Steps.ToList() ?? [];
        clock = recipe?.Timing;
        savedLockTarget = lockTarget = recipe?.LockTarget ?? false;
        trigger = recipe?.Trigger;
        savedTriggerEnabled = triggerEnabled = recipe?.Enabled ?? true;
        allowProgram = recipe?.AllowProgram ?? false;
        favorite.Checked = recipe?.Favorite ?? false;
        savedName = name.Text;
        savedSteps = steps.ToArray();
        savedClock = clock;
        savedTrigger = trigger;
        savedAllowProgram = allowProgram;
        savedFavorite = favorite.Checked;
        if (!keepHistory)
        {
            undoSteps.Clear();
            redoSteps.Clear();
        }
        UpdateSelection();
        paletteArea.Hide();
        loading = false;
        dirty = false;
        UpdateState();
        RefreshSteps(selection);
        RefreshSlotBoard();
    }

    private void EditSettings()
    {
        using var dialog = new MacroSettingsDialog(clock, trigger, allowProgram, lockTarget, ActiveScheme.GShiftTrigger);
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        clock = dialog.Clock;
        lockTarget = dialog.LockTarget;
        trigger = dialog.Trigger;
        allowProgram = dialog.AllowProgram;
        MarkDirty();
        RefreshSteps(selected);
    }

    private void ShowTriggerOverview()
    {
        using var dialog = new TriggerOverviewDialog(ActiveScheme.Macros, id =>
        {
            if (ActiveScheme.Macros.Find(macro => macro.Id == id) is not MacroRecipe recipe ||
                (activeId == id && !temporary) || !ConfirmDiscard())
                return;
            if (!MatchesFilter(recipe, filter.Text.Trim()))
                filter.Clear();
            LoadDraft(recipe);
        });
        dialog.ShowDialog(this);
    }

    private void EditMacroCode()
    {
        using var dialog = new MacroCodeDialog<MacroRecipe>("宏代码", MacroCode.Write(Current), MacroCode.ReadMacro);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result is not MacroRecipe recipe)
            return;
        loading = true;
        name.Text = recipe.Name;
        steps = recipe.Steps.ToList();
        clock = recipe.Timing;
        lockTarget = recipe.LockTarget;
        trigger = recipe.Trigger;
        triggerEnabled = recipe.Enabled;
        allowProgram = false;
        undoSteps.Clear();
        redoSteps.Clear();
        loading = false;
        FinishEdit(-1);
    }

    private void EditSchemeCode()
    {
        using var dialog = new MacroCodeDialog<MacroScheme>("方案代码", MacroCode.Write(ActiveScheme), MacroCode.ReadScheme);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result is not MacroScheme scheme || !ConfirmDiscard())
            return;
        AddScheme(scheme);
    }

    private void CreateScheme()
    {
        if (!ConfirmDiscard())
            return;
        if (PromptName("新建方案", "") is string newName)
            AddScheme(new MacroScheme { Name = newName });
    }

    private string? PromptName(string title, string initial)
    {
        using var dialog = new Form { Text = title, ClientSize = new Size(410, 110), Font = Font,
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false };
        var planName = new TextBox { Width = 350, MaxLength = 100, AccessibleName = "方案名称", Text = initial };
        var ok = Theme.Button("确定", primary: true);
        var cancel = Theme.Button("取消");
        ok.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        ok.Enabled = initial.Trim().Length > 0;
        planName.TextChanged += (_, _) => ok.Enabled = planName.Text.Trim().Length > 0;
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        dialog.Controls.Add(Theme.Stack(new Padding(14),
            (planName, SizeType.AutoSize, 0), (Theme.Row(ok, cancel), SizeType.AutoSize, 0)));
        planName.SelectAll();
        return dialog.ShowDialog(this) == DialogResult.OK ? planName.Text.Trim() : null;
    }

    internal bool RenameScheme(string name, bool confirm = true)
    {
        var current = ActiveScheme;
        var renamed = new MacroScheme { Id = current.Id, Name = name.Trim(), Macros = current.Macros, GShiftTrigger = current.GShiftTrigger };
        if (!renamed.IsValid())
        {
            StatusChanged?.Invoke("方案名称无效，或方案包含无效的宏。");
            return false;
        }
        if (renamed.Name == current.Name)
            return true;
        bool discardDraft = confirm && dirty;
        if (discardDraft && !ConfirmDiscard())
            return false;
        var updated = new MacroWorkspace { ActiveScheme = current.Id,
            Schemes = workspace.Schemes.Select(scheme => scheme.Id == current.Id ? renamed : scheme).ToList() };
        if (!Store(updated))
            return false;
        PopulateSchemes();
        if (discardDraft)
        {
            Scratch = null;
            LoadDraft(renamed.Macros.Find(recipe => recipe.Id == activeId));
        }
        StatusChanged?.Invoke(TriggerConflict ?? $"方案已重命名为「{renamed.Name}」。");
        return true;
    }

    internal bool DeleteScheme(bool confirm = true)
    {
        if (workspace.Schemes.Count <= 1)
        {
            StatusChanged?.Invoke("至少保留一个方案。");
            return false;
        }
        var current = ActiveScheme;
        if (confirm && (!ConfirmDiscard() || MessageBox.Show(this,
            $"删除方案「{current.Name}」及其 {current.Macros.Count} 个宏？", "删除方案",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes))
            return false;
        var remaining = workspace.Schemes.Where(scheme => scheme.Id != current.Id).ToList();
        var next = remaining[0];
        if (!Store(new MacroWorkspace { ActiveScheme = next.Id, Schemes = remaining }, disarm: true))
            return false;
        PopulateSchemes();
        PopulatePresets();
        Scratch = null;
        LoadDraft(next.Macros.FirstOrDefault());
        StatusChanged?.Invoke($"已删除方案「{current.Name}」，当前为「{next.Name}」。触发器总开关已关闭。");
        return true;
    }

    private void CreateTemplate(string template)
    {
        if (!ConfirmDiscard())
            return;
        var recipe = template == "循环输入"
            ? new MacroRecipe
            {
                Name = UniqueName("循环输入"),
                Steps =
                [
                    new MacroStep { Kind = ActionKind.LoopStart, Repetitions = 3 },
                    new MacroStep { Kind = ActionKind.Text, Text = "示例文字" },
                    new MacroStep { Kind = ActionKind.Wait, Units = 250 },
                    new MacroStep { Kind = ActionKind.LoopEnd },
                ],
            }
            : new MacroRecipe
            {
                Name = UniqueName("按键与等待"),
                Steps =
                [
                    new MacroStep { Kind = ActionKind.Keys, Key = Keys.Enter },
                    new MacroStep { Kind = ActionKind.Wait, Units = 250 },
                ],
            };
        if (SaveMacros(ActiveScheme.Macros.Append(recipe).ToList()))
        {
            LoadDraft(recipe);
            StatusChanged?.Invoke($"已从「{template}」创建宏，请按需修改后保存。");
        }
    }

    private void AddScheme(MacroScheme scheme)
    {
        var updated = new MacroWorkspace { ActiveScheme = scheme.Id, Schemes = [.. workspace.Schemes, scheme] };
        if (!Store(updated, disarm: true))
            return;
        PopulateSchemes();
        PopulatePresets();
        Scratch = null;
        LoadDraft(scheme.Macros.FirstOrDefault());
        StatusChanged?.Invoke(TriggerConflict ?? "方案已保存。");
    }

    private void Save()
    {
        ApplyInline();
        var recipe = Current;
        string? error = string.IsNullOrWhiteSpace(name.Text) ? "请填写宏名称。" : recipe.Validate();
        if (error is not null)
        {
            StatusChanged?.Invoke(error);
            return;
        }
        var macros = ActiveScheme.Macros.ToList();
        int index = macros.FindIndex(item => item.Id == recipe.Id);
        if (index < 0)
            macros.Add(recipe);
        else
            macros[index] = recipe;
        if (SaveMacros(macros))
        {
            bool clearedScratch = Scratch is not null;
            Scratch = null;
            LoadDraft(recipe, keepHistory: true);
            string status = TriggerConflict ?? "宏已加密保存。";
            StatusChanged?.Invoke(clearedScratch ? status + " 快速粘贴已清空。" : status);
        }
    }

    private void ToggleTrigger()
    {
        if (presets.SelectedItem is not MacroRecipe recipe || recipe.Id != activeId)
            return;
        bool wasEnabled = recipe.Enabled;
        recipe.Enabled = !wasEnabled;
        if (!SaveMacros(ActiveScheme.Macros))
        {
            recipe.Enabled = wasEnabled;
            return;
        }
        savedTriggerEnabled = triggerEnabled = recipe.Enabled;
        MarkDirty();
        StatusChanged?.Invoke(TriggerConflict ?? (recipe.Enabled ? "已启用宏触发器。" : "已停用宏触发器。"));
    }

    private void Delete()
    {
        if (activeId is not Guid id ||
            MessageBox.Show(this, "删除这个宏？", "宏工作台", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        if (SaveMacros(ActiveScheme.Macros.Where(recipe => recipe.Id != id).ToList()))
        {
            Scratch = null;
            LoadDraft(null);
            StatusChanged?.Invoke("宏已删除。");
        }
    }

    private void DuplicateMacro()
    {
        if (activeId is not Guid || !ConfirmDiscard())
            return;
        MacroRecipe? source = ActiveScheme.Macros.FirstOrDefault(macro => macro.Id == activeId.Value);
        if (source is null)
        {
            StatusChanged?.Invoke("找不到要复制的已保存宏。");
            return;
        }
        MacroRecipe copy;
        try
        {
            copy = MacroCode.ReadMacro(MacroCode.Write(source));
        }
        catch (FormatException error)
        {
            StatusChanged?.Invoke(error.Message);
            return;
        }
        copy.Id = Guid.NewGuid();
        copy.Name = UniqueName(copy.Name);
        copy.Trigger = null;
        copy.AllowProgram = false;
        copy.Favorite = false;
        if (SaveMacros(ActiveScheme.Macros.Append(copy).ToList()))
        {
            LoadDraft(copy);
            StatusChanged?.Invoke("已复制宏，触发器和本机调用权限已关闭。");
        }
    }

    private string UniqueName(string original)
    {
        string baseName = string.IsNullOrWhiteSpace(original) ? "未命名宏" : original.Trim();
        string candidate = baseName + " 副本";
        int suffix = 2;
        while (ActiveScheme.Macros.Any(macro =>
            string.Equals(macro.Name, candidate, StringComparison.OrdinalIgnoreCase)))
            candidate = baseName + $" 副本 {suffix++}";
        return candidate.Length <= 100 ? candidate : candidate.Substring(0, 100);
    }

    private bool SaveMacros(List<MacroRecipe> macros)
    {
        var scheme = new MacroScheme { Id = ActiveScheme.Id, Name = ActiveScheme.Name, Macros = macros, GShiftTrigger = ActiveScheme.GShiftTrigger };
        var updated = new MacroWorkspace { ActiveScheme = scheme.Id,
            Schemes = workspace.Schemes.Select(item => item.Id == scheme.Id ? scheme : item).ToList() };
        if (!Store(updated))
            return false;
        PopulateSchemes();
        PopulatePresets();
        RefreshSlotBoard();
        return true;
    }

    private bool Store(MacroWorkspace updated, bool disarm = false)
    {
        if (!storage.TrySave(updated))
        {
            StatusChanged?.Invoke("保存失败，原有宏文件已保留。");
            return false;
        }
        workspace = updated;
        if (disarm && arm.Checked)
            arm.Checked = false;
        else
            WorkspaceChanged?.Invoke();
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopRecording(commit: false);
            recordTimer.Dispose();
            triggerQuickMenu.Dispose();
            menus.Dispose();
            presetMenu.Dispose();
            schemeMenu.Dispose();
            stepMenu.Dispose();
            tips.Dispose();
        }
        base.Dispose(disposing);
    }
}
