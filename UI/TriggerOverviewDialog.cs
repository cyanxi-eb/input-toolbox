using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class TriggerOverviewDialog : Form
{
    private readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false, RowHeadersVisible = false, MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        BackgroundColor = Theme.Surface, AccessibleName = "方案触发器",
    };
    private readonly Label warning = Theme.Label("");
    private readonly Button spyButton = Theme.Button("◎ 识别按键/按钮", subtle: true);
    private readonly Label spyStatus = Theme.Label("点击「识别按键/按钮」后按下键盘、鼠标或 G502 按钮，即可快速定位对应宏。", 8.8f);
    private readonly IReadOnlyList<MacroRecipe> sourceMacros;
    private readonly Timer spyTimer = new() { Interval = 20 };
    private TriggerHooks? spyHooks;
    private G502ButtonSession? spyG502;
    private TriggerRecording? spyRecording;
    private bool spying;

    internal TriggerOverviewDialog(IReadOnlyList<MacroRecipe> macros, Action<Guid> select)
    {
        sourceMacros = macros;
        Text = "触发器总览与按键识别";
        ClientSize = new Size(760, 468);
        MinimumSize = new Size(520, 310);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        BackColor = Theme.Surface;
        Font = Theme.UiFont(9.5f);

        grid.Columns.Add("macro", "宏");
        grid.Columns.Add("type", "类型");
        grid.Columns.Add("binding", "参数");
        grid.Columns.Add("enabled", "启用");
        grid.Columns[2].FillWeight = 145;
        grid.Columns[3].FillWeight = 55;
        var conflicts = new HashSet<Guid>();
        foreach (var (first, duplicate) in MacroTrigger.TriggerConflicts(macros))
        {
            conflicts.Add(first.Id);
            conflicts.Add(duplicate.Id);
        }
        foreach (var macro in macros)
        {
            var (kind, parameter) = Describe(macro.Trigger);
            int index = grid.Rows.Add(macro.Name, kind, parameter, macro.Enabled ? "已启用" : "已停用");
            var row = grid.Rows[index];
            row.Tag = macro.Id;
            if (conflicts.Contains(macro.Id))
            {
                var style = row.DefaultCellStyle;
                style.ForeColor = style.SelectionForeColor = Theme.Danger;
                style.BackColor = style.SelectionBackColor = Theme.DangerLight;
            }
        }
        string? conflict = MacroTrigger.ValidateTriggers(macros);
        warning.Text = conflict ?? "未发现启用中的触发器冲突。";
        warning.ForeColor = conflict is null ? Theme.Muted : Theme.Danger;
        warning.AutoSize = false;
        warning.Dock = DockStyle.Fill;
        warning.AutoEllipsis = true;
        warning.TextAlign = ContentAlignment.MiddleLeft;
        grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0 || grid.Rows[e.RowIndex].Tag is not Guid id)
                return;
            StopSpy();
            Close();
            select(id);
        };

        spyStatus.ForeColor = Theme.Muted;
        spyStatus.AutoSize = false;
        spyStatus.Dock = DockStyle.Fill;
        spyStatus.AutoEllipsis = true;
        spyStatus.TextAlign = ContentAlignment.MiddleLeft;
        spyStatus.Margin = new Padding(8, 0, 0, 0);
        spyButton.MinimumSize = new Size(132, 30);
        spyButton.Click += (_, _) =>
        {
            if (spying)
                StopSpy();
            else
                StartSpy();
        };

        var spyBar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 8),
        };
        spyBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        spyBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        spyBar.Controls.Add(spyButton, 0, 0);
        spyBar.Controls.Add(spyStatus, 1, 0);

        var openSelected = Theme.Button("跳转到选中宏", primary: true);
        openSelected.Enabled = grid.Rows.Count > 0;
        openSelected.Click += (_, _) =>
        {
            if (grid.SelectedRows.Count > 0 && grid.SelectedRows[0].Tag is Guid id)
            {
                StopSpy();
                Close();
                select(id);
            }
        };
        var close = Theme.Button("关闭");
        close.DialogResult = DialogResult.Cancel;
        CancelButton = close;
        var bottom = Theme.Row(openSelected, close);
        bottom.FlowDirection = FlowDirection.RightToLeft;
        bottom.Controls.SetChildIndex(close, 0);

        Controls.Add(Theme.Stack(new Padding(14),
            (spyBar, SizeType.AutoSize, 0),
            (grid, SizeType.Percent, 100),
            (warning, SizeType.Absolute, 34),
            (bottom, SizeType.AutoSize, 0)));

        spyTimer.Tick += (_, _) =>
        {
            spyG502?.Drain((input, _) => ReadSpyInput(input, Cursor.Position));
            if (spyRecording?.Result is TriggerBinding detected)
                HandleDetectedBinding(detected);
            else if (spyRecording?.Feedback is string fb)
                spyStatus.Text = fb;
        };
        Deactivate += (_, _) => StopSpy();
        FormClosed += (_, _) => StopSpy();
    }

    internal static IReadOnlyList<MacroRecipe> FindMatchingMacros(IReadOnlyList<MacroRecipe> macros, TriggerBinding binding) =>
        macros.Where(m => m.Trigger is { UsesBinding: true } trig && TriggerBinding.From(trig).Matches(binding)).ToArray();

    private void StartSpy()
    {
        if (spying)
            return;
        spying = true;
        spyRecording = new TriggerRecording();
        spyHooks = new TriggerHooks(() => false, (_, _) => { }, capture: ReadSpyInput);
        bool ok = spyHooks.Install();
        spyG502 = new G502ButtonSession(capture: true);
        spyButton.Text = "⬤ 正在识别… (取消)";
        spyButton.BackColor = Theme.DangerLight;
        spyButton.ForeColor = Theme.Danger;
        spyButton.FlatAppearance.BorderColor = Theme.DangerBorder;
        spyStatus.ForeColor = Theme.Accent;
        spyStatus.Text = ok
            ? "现在按下任意键盘键、组合键、鼠标键或 G502 物理按钮…"
            : "未能开启系统键鼠钩子，但仍可尝试按下 G502 按钮。";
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
        spyButton.Text = "◎ 识别按键/按钮";
        spyButton.BackColor = Theme.SurfaceSubtle;
        spyButton.ForeColor = Theme.Text;
        spyButton.FlatAppearance.BorderColor = Theme.Border;
    }

    private bool ReadSpyInput(TriggerHooks.TriggerEvent input, Point? point)
    {
        if (!spying || spyRecording is null || ActiveForm != this)
            return false;
        // Allow clicking the spy button itself to cancel cleanly.
        if (input.Kind == TriggerKind.MouseButton && input.Button == TriggerButton.Left && point is Point pt &&
            spyButton.RectangleToScreen(spyButton.ClientRectangle).Contains(pt))
            return false;
        return spyRecording.Read(input, inside: true);
    }

    private void HandleDetectedBinding(TriggerBinding detected)
    {
        StopSpy();
        var matches = FindMatchingMacros(sourceMacros, detected);
        if (matches.Count == 0)
        {
            spyStatus.ForeColor = Theme.Warning;
            spyStatus.Text = $"已识别「{detected}」，当前方案中暂无宏绑定此按键。";
            return;
        }
        var targetId = matches[0].Id;
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (row.Tag is Guid id && id == targetId)
            {
                row.Selected = true;
                grid.FirstDisplayedScrollingRowIndex = row.Index;
                break;
            }
        }
        spyStatus.ForeColor = Theme.Success;
        string names = string.Join("、", matches.Select(m => $"「{m.Name}」"));
        spyStatus.Text = matches.Count == 1
            ? $"已定位「{detected}」→ {names}（双击或点击「跳转到选中宏」编辑）。"
            : $"已定位「{detected}」→ 共 {matches.Count} 个宏绑定：{names}。";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopSpy();
            spyTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    private static (string Kind, string Parameter) Describe(MacroTrigger? trigger) => trigger?.Kind switch
    {
        TriggerKind.Shortcut => ("按键触发", TriggerBinding.From(trigger).ToString()),
        TriggerKind.Interval => ("固定间隔", $"每 {trigger.Seconds} 秒 · {trigger.TargetExe}"),
        TriggerKind.Daily => ("每天指定时间", $"{trigger.MinuteOfDay / 60:00}:{trigger.MinuteOfDay % 60:00} · {trigger.TargetExe}"),
        TriggerKind.Foreground => ("目标应用进入前台", trigger.TargetExe ?? ""),
        TriggerKind.Key or TriggerKind.MouseButton => ("按键触发", DescribeRaw(TriggerBinding.From(trigger).ToString(), trigger)),
        _ => ("手动", "—"),
    };

    private static string DescribeRaw(string key, MacroTrigger trigger)
    {
        string prefix = trigger.GShift ? "[G-Shift] " : "";
        return string.IsNullOrEmpty(trigger.TargetExe)
            ? $"{prefix}{key} · {trigger.Mode}" : $"{prefix}{key} · {trigger.Mode} · {trigger.TargetExe}";
    }
}
