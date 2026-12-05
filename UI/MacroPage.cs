using System;
using System.Collections.Generic;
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
    };
    private readonly TextBox filter = new() { Dock = DockStyle.Fill, AccessibleName = "搜索宏" };
    private readonly TextBox name = new() { Dock = DockStyle.Fill, MaxLength = 100, AccessibleName = "宏名称" };
    private readonly CheckBox favorite = new() { Text = "收藏", AutoSize = true, AccessibleName = "收藏宏" };
    private readonly MacroSequence sequence = new();
    private readonly MacroTimeline timeline = new();
    private readonly ListView stepsView = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
        HeaderStyle = ColumnHeaderStyle.Nonclickable, HideSelection = false, AccessibleName = "宏步骤",
        BorderStyle = BorderStyle.FixedSingle, Visible = false,
    };
    private readonly Panel board = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 7, 0, 7) };
    private readonly Panel timelinePane = new() { Dock = DockStyle.Fill, BackColor = Theme.Background, Visible = false };
    private readonly Button play = Theme.Button("运行宏", primary: true);
    private readonly Button preflight = Theme.Button("预检");
    private readonly Button stop = Theme.Button("全部停止");
    private readonly Button save = Theme.Button("保存");
    private readonly Button edit = Theme.Button("编辑");
    private readonly Button copy = Theme.Button("复制");
    private readonly Button remove = Theme.Button("移除");
    private readonly Button up = Theme.Button("提前");
    private readonly Button down = Theme.Button("延后");
    private readonly Button undo = Theme.Button("撤销");
    private readonly Button redo = Theme.Button("重做");
    private readonly ToolStripMenuItem delete = new("删除当前宏");
    private readonly Label state = Theme.Label("");
    private readonly Label detail = Theme.Label("");
    private readonly Label inlineUnit = Theme.Label("");
    private readonly NumericUpDown inlineValue = new() { Width = 102, AccessibleName = "等待量或循环次数" };
    private readonly FlowLayoutPanel inlineEditor;
    private readonly TableLayoutPanel inlineRow;
    private readonly FlowLayoutPanel palette = Theme.Row();
    private readonly Label paletteLocation = Theme.Label("");
    private readonly TableLayoutPanel paletteArea;
    private readonly RadioButton sequenceView = ViewOption("序列");
    private readonly RadioButton timelineView = ViewOption("时间轴");
    private readonly RadioButton listView = ViewOption("列表");
    private readonly CheckBox arm = new() { Text = "启用全部触发器", AutoSize = true, Margin = new Padding(0, 7, 0, 8) };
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
        var schemeOptions = Theme.Button("方案 ▾");
        schemeOptions.MinimumSize = new Size(56, 32);
        schemeOptions.Padding = new Padding(3, 0, 3, 0);
        schemeOptions.Margin = new Padding(0, 0, 2, 0);
        var create = Theme.Button("＋ 新建宏");
        var paste = Theme.Button("粘贴临时文字（替代草稿）");
        var options = Theme.Button("更多 ▾");
        var shortcuts = Theme.Button("快捷键");
        var add = Theme.Button("＋ 添加动作");
        add.Name = "addAction";
        var applyInline = Theme.Button("应用");
        inlineUnit.Margin = new Padding(3, 6, 8, 0);
        inlineValue.Margin = new Padding(0, 4, 0, 0);
        inlineEditor = Theme.Row(inlineValue, inlineUnit, applyInline);
        inlineEditor.Dock = DockStyle.None;
        inlineRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty,
        };
        inlineRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        inlineRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        inlineRow.Controls.Add(detail, 0, 0);
        inlineRow.Controls.Add(inlineEditor, 1, 0);

        state.ForeColor = detail.ForeColor = Theme.Muted;
        state.Margin = new Padding(12, 0, 0, 4);
        name.Margin = new Padding(0, 1, 15, 0);
        detail.AutoSize = false;
        detail.MinimumSize = new Size(0, 30);
        detail.Dock = DockStyle.Fill;
        detail.AutoEllipsis = true;
        detail.UseMnemonic = false;
        detail.TextAlign = ContentAlignment.MiddleLeft;
        timelinePane.Controls.Add(timeline);
        board.BorderStyle = BorderStyle.FixedSingle;
        board.Controls.AddRange([sequence, timelinePane, stepsView]);

        stepsView.Columns.Add("顺序", 58);
        stepsView.Columns.Add("动作", 125);
        stepsView.Columns.Add("内容", 435);

        palette.WrapContents = true;
        palette.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        paletteLocation.ForeColor = Theme.Muted;
        paletteArea = Theme.Stack(new Padding(0, 6, 0, 2),
            (paletteLocation, SizeType.AutoSize, 0), (palette, SizeType.AutoSize, 0));
        paletteArea.Visible = false;
        foreach (string category in ActionCatalog.Categories)
        {
            var heading = Theme.Label(category, 10, bold: true);
            heading.Margin = new Padding(0, 6, 0, 2);
            palette.Controls.Add(heading);
            palette.SetFlowBreak(heading, true);
            foreach (var descriptor in ActionCatalog.Descriptors.Where(item =>
                item.Category == category))
                AddPaletteButton(descriptor.Kind);
        }

        var macroList = Theme.Label("宏库", 12, bold: true);
        macroList.Margin = new Padding(0, 13, 0, 4);
        var schemeLabel = Theme.Label("宏方案", 10, bold: true);
        schemes.Dock = DockStyle.Fill;
        schemes.DrawMode = DrawMode.OwnerDrawFixed;
        schemes.ItemHeight = 22;
        schemes.DropDownWidth = 320;
        schemes.DrawItem += DrawScheme;
        schemes.MinimumSize = new Size(80, 0);
        schemes.Margin = new Padding(0, 4, 5, 0);
        var schemeRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Height = 32, Margin = Padding.Empty,
        };
        schemeRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        schemeRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        schemeRow.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        schemeRow.Controls.Add(schemes, 0, 0);
        schemeRow.Controls.Add(schemeOptions, 1, 0);
        presets.DrawMode = DrawMode.OwnerDrawFixed;
        presets.ItemHeight = 30;
        presets.DrawItem += DrawMacro;
        create.Dock = paste.Dock = DockStyle.Top;
        create.Margin = new Padding(0, 6, 0, 6);
        paste.Margin = Padding.Empty;
        var libraryColumn = Theme.Stack(new Padding(12),
            (schemeLabel, SizeType.AutoSize, 0),
            (schemeRow, SizeType.AutoSize, 0),
            (arm, SizeType.AutoSize, 0),
            (macroList, SizeType.AutoSize, 0),
            (Theme.Label("按名称或动作搜索"), SizeType.AutoSize, 0),
            (filter, SizeType.AutoSize, 0),
            (presets, SizeType.Percent, 100),
            (create, SizeType.AutoSize, 0),
            (paste, SizeType.AutoSize, 0));
        libraryColumn.BackColor = Color.White;
        libraryColumn.AutoScroll = true;
        libraryColumn.MinimumSize = new Size(220, 0);
        var viewOptions = Theme.Row(sequenceView, timelineView, listView, add);
        var headerButtons = Theme.Row(shortcuts, options, stop, preflight, play, save);
        headerButtons.FlowDirection = FlowDirection.RightToLeft;
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 0, 0, 10),
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var nameHeader = Theme.Stack(Padding.Empty,
            (Theme.Row(Theme.Label("宏名称", 10, bold: true), state, favorite), SizeType.AutoSize, 0),
            (name, SizeType.AutoSize, 0));
        nameHeader.AutoSize = true;
        nameHeader.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        header.Controls.Add(nameHeader, 0, 0);
        header.Controls.Add(headerButtons, 1, 0);

        var editorColumn = Theme.Stack(new Padding(16, 0, 0, 0),
            (header, SizeType.AutoSize, 0),
            (viewOptions, SizeType.AutoSize, 0),
            (paletteArea, SizeType.Absolute, 0),
            (board, SizeType.Percent, 100),
            (inlineRow, SizeType.AutoSize, 0),
            (Theme.Row(edit, copy, up, down, remove, undo, redo), SizeType.AutoSize, 0));
        var paletteRow = editorColumn.RowStyles[2];
        void FitPalette()
        {
            int width = editorColumn.ClientSize.Width - editorColumn.Padding.Horizontal - paletteArea.Padding.Horizontal;
            int height = 0;
            if (paletteArea.Visible && width > 0)
            {
                // Measure wrapping at the editor's real width, even when this row is collapsed.
                var available = new Size(width, 0);
                height = paletteArea.Padding.Vertical + paletteLocation.Margin.Vertical +
                    paletteLocation.GetPreferredSize(available).Height + palette.GetPreferredSize(available).Height;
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
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 224));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        columns.Controls.Add(libraryColumn, 0, 0);
        columns.Controls.Add(editorColumn, 1, 0);
        Controls.Add(columns);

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
        menus.Items.Add("时钟与触发", null, (_, _) => EditSettings());
        menus.Items.Add("宏代码", null, (_, _) => EditMacroCode());
        menus.Items.Add("快捷键", null, (_, _) => ShortcutSettingsRequested?.Invoke());
        menus.Items.Add("触发器总览…", null, (_, _) => ShowTriggerOverview());
        menus.Items.Add("运行记录", null, (_, _) => LogRequested?.Invoke());
        var stopCurrent = menus.Items.Add("停止当前宏", null, (_, _) => StopCurrentRequested?.Invoke(draftId));
        menus.Opening += (_, _) => stopCurrent.Enabled = running;
        menus.Items.Add("插入临时文字动作", null, (_, _) => InsertClipboardText(NextInsertion()));
        menus.Items.Add("复制当前宏", null, (_, _) => DuplicateMacro());
        menus.Items.Add(new ToolStripSeparator());
        menus.Items.Add("清除临时文字", null, (_, _) => ClearScratch());
        menus.Items.Add(delete);
        options.Click += (_, _) => menus.Show(options, new Point(0, options.Height));
        shortcuts.Click += (_, _) => ShortcutSettingsRequested?.Invoke();
        var before = stepMenu.Items.Add("在选中动作前插入", null, (_, _) => ShowPalette(selected));
        stepMenu.Items.Add("在选中动作后插入", null, (_, _) => ShowPalette(NextInsertion()));
        var pasteAction = stepMenu.Items.Add("在选中动作后插入剪贴板文字", null, (_, _) => InsertClipboardText(NextInsertion()));
        var copyAction = stepMenu.Items.Add("复制步骤", null, (_, _) => CopyStep());
        var deleteAction = stepMenu.Items.Add("移除步骤", null, (_, _) => Remove());
        stepMenu.Opening += (_, _) => before.Enabled = copyAction.Enabled = deleteAction.Enabled = pasteAction.Enabled = selected >= 0;
        sequence.ContextMenuStrip = stepMenu;

        name.TextChanged += (_, _) => MarkDirty();
        favorite.CheckedChanged += (_, _) => MarkDirty();
        schemes.SelectedIndexChanged += (_, _) => SwitchScheme();
        presets.SelectedIndexChanged += (_, _) => ChangePreset();
        var toggleTrigger = presetMenu.Items.Add("停用宏触发器", null, (_, _) => ToggleTrigger());
        presetMenu.Opening += (_, args) =>
        {
            if (presets.SelectedItem is not MacroRecipe recipe || recipe.Id != activeId)
                args.Cancel = true;
            else
                toggleTrigger.Text = recipe.Enabled ? "停用宏触发器" : "启用宏触发器";
        };
        presets.MouseDown += (_, args) =>
        {
            if (args.Button == MouseButtons.Right && presets.IndexFromPoint(args.Location) is int index && index >= 0)
                presets.SelectedIndex = index;
        };
        presets.ContextMenuStrip = presetMenu;
        filter.TextChanged += (_, _) => PopulatePresets();
        arm.CheckedChanged += (_, _) => WorkspaceChanged?.Invoke();
        paste.Click += (_, _) => PasteClipboard();
        save.Click += (_, _) => Save();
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
        sequenceView.Checked = true;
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
        PopulateSchemes();
        PopulatePresets();
        LoadDraft(ActiveScheme.Macros.FirstOrDefault());
    }

    private void AddPaletteButton(ActionKind kind)
    {
        var item = Theme.Button(MacroStep.NameOf(kind));
        item.Margin = new Padding(0, 0, 6, 5);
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
    }

    private void DrawMacro(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= presets.Items.Count)
            return;
        bool selectedItem = (e.State & DrawItemState.Selected) != 0;
        using var fill = new SolidBrush(selectedItem ? Theme.AccentLight : Color.White);
        e.Graphics.FillRectangle(fill, e.Bounds);
        var bounds = e.Bounds;
        bounds.Inflate(-8, 0);
        var macro = presets.Items[e.Index] as MacroRecipe;
        bool marked = macro?.Enabled == true && runningIds.Contains(macro.Id);
        string label = MacroLabel(macro, marked);
        if (marked)
        {
            using var dot = new SolidBrush(Theme.Accent);
            e.Graphics.FillEllipse(dot, e.Bounds.Left + 2, e.Bounds.Top + (e.Bounds.Height - 6) / 2, 6, 6);
            bounds.X += 10;
            bounds.Width -= 10;
            label = label.Substring(2);
        }
        TextRenderer.DrawText(e.Graphics, label, presets.Font, bounds,
            macro?.Enabled == false ? Theme.Muted : selectedItem ? Theme.Accent : Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
            TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        if ((e.State & DrawItemState.Focus) != 0 && presets.Focused)
            e.DrawFocusRectangle();
    }
    internal static string MacroLabel(MacroRecipe? macro, bool running) =>
        (running && macro?.Enabled == true ? "● " : "") +
        (macro?.Favorite == true ? "★ " : "") + (macro?.Name ?? "当前草稿");

    internal MacroRecipe? Scratch { get; private set; }
    internal IReadOnlyDictionary<Guid, string> RunProgress => progresses;
    internal string DetailText => detail.Text;
    internal IReadOnlyList<MacroRecipe> ArmedRecipes => ActiveScheme.Macros.Where(macro => macro.Enabled).ToArray();
    internal string? TriggerConflict => MacroTrigger.ValidateTriggers(ActiveScheme.Macros);
    internal IReadOnlyList<MacroScheme> SavedSchemes => workspace.Schemes;
    internal MacroWorkspace SavedWorkspace => workspace;
    internal bool LoadFailed => storage.ReadFailed;
    internal void SetTriggersArmed(bool value) => arm.Checked = value;
    internal bool TriggersArmed => arm.Checked;
    internal bool EditingText => name.Focused || inlineValue.ContainsFocus;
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
            presets.Invalidate();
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
            case Keys.Alt | Keys.Up when listView.Checked:
                if (selected > 0)
                    MoveStep(selected, selected - 1);
                return true;
            case Keys.Alt | Keys.Down when listView.Checked:
                if (selected >= 0 && selected < steps.Count - 1)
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
            MinimumSize = new Size(54, 32), Margin = new Padding(0, 0, 4, 0), FlatStyle = FlatStyle.Flat,
            BackColor = Color.White, ForeColor = Theme.Muted, UseVisualStyleBackColor = false,
        };
        option.FlatAppearance.BorderColor = Theme.Border;
        option.FlatAppearance.CheckedBackColor = Theme.AccentLight;
        option.CheckedChanged += (_, _) => option.ForeColor = option.Checked ? Theme.Accent : Theme.Muted;
        return option;
    }

    private void ChangeView()
    {
        sequence.Visible = sequenceView.Checked;
        timelinePane.Visible = timelineView.Checked;
        stepsView.Visible = listView.Checked;
        if (stepsView.Visible && selected >= 0)
            stepsView.Items[selected].EnsureVisible();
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
        state.Text = storage.ReadFailed ? storage.ReadError ?? "读取失败，原文件已保留" : dirty ? "有未保存的修改" :
            temporary ? "临时输入 · 仅内存" : activeId.HasValue ? "已保存" : "新建宏";
    }

    private void RefreshButtons()
    {
        play.Enabled = !running && steps.Count > 0;
        stop.Enabled = runningIds.Count > 0;
        stop.Text = runningIds.Count > 1 ? $"全部停止（{runningIds.Count}）" : "全部停止";
        save.Enabled = steps.Count > 0 && (dirty || activeId is null);
        edit.Enabled = copy.Enabled = remove.Enabled = selected >= 0;
        up.Enabled = selected > 0;
        down.Enabled = selected >= 0 && selected < steps.Count - 1;
        delete.Enabled = activeId.HasValue;
        undo.Enabled = undoSteps.Count > 0;
        redo.Enabled = redoSteps.Count > 0;
        string message = running && progresses.TryGetValue(draftId, out string progress) ? progress :
            selected < 0 ? (steps.Count == 0 ? "添加第一个动作，或粘贴临时文字。" : $"{steps.Count} 步 · 可拖动或使用方向键选择") :
                $"第 {selected + 1} 步 · {steps[selected].TypeName} · {Describe(steps[selected])}";
        detail.Text = runningIds.Count > 1 ? $"{runningIds.Count} 个宏运行中 · {message}" :
            runningIds.Count == 1 && !running ? $"另一个宏正在运行 · {message}" : message;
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
        paletteArea.Hide();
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
        using var fill = new SolidBrush(selectedItem ? Theme.AccentLight : Color.White);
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
    }

    private void EditSettings()
    {
        using var dialog = new MacroSettingsDialog(clock, trigger, allowProgram, lockTarget);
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
        var renamed = new MacroScheme { Id = current.Id, Name = name.Trim(), Macros = current.Macros };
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
        var scheme = new MacroScheme { Id = ActiveScheme.Id, Name = ActiveScheme.Name, Macros = macros };
        var updated = new MacroWorkspace { ActiveScheme = scheme.Id,
            Schemes = workspace.Schemes.Select(item => item.Id == scheme.Id ? scheme : item).ToList() };
        if (!Store(updated))
            return false;
        PopulateSchemes();
        PopulatePresets();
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
            menus.Dispose();
            presetMenu.Dispose();
            schemeMenu.Dispose();
            stepMenu.Dispose();
        }
        base.Dispose(disposing);
    }
}
