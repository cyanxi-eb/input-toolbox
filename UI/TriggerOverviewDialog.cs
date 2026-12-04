using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class TriggerOverviewDialog : Form
{
    private readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false, RowHeadersVisible = false, MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        BackgroundColor = Color.White, AccessibleName = "方案触发器",
    };
    private readonly Label warning = Theme.Label("");

    internal TriggerOverviewDialog(IReadOnlyList<MacroRecipe> macros, Action<Guid> select)
    {
        Text = "触发器总览";
        ClientSize = new Size(720, 420);
        MinimumSize = new Size(500, 280);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        Font = new Font("Segoe UI", 10F);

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
                style.ForeColor = style.SelectionForeColor = Color.FromArgb(198, 40, 40);
                style.BackColor = style.SelectionBackColor = Color.FromArgb(255, 232, 232);
            }
        }
        string? conflict = MacroTrigger.ValidateTriggers(macros);
        warning.Text = conflict ?? "未发现启用中的触发器冲突。";
        warning.ForeColor = conflict is null ? Theme.Muted : Color.Firebrick;
        warning.AutoSize = false;
        warning.Dock = DockStyle.Fill;
        warning.AutoEllipsis = true;
        warning.TextAlign = ContentAlignment.MiddleLeft;
        grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0 || grid.Rows[e.RowIndex].Tag is not Guid id)
                return;
            Close();
            select(id);
        };

        var close = Theme.Button("关闭");
        close.DialogResult = DialogResult.Cancel;
        CancelButton = close;
        Controls.Add(Theme.Stack(new Padding(14), (grid, SizeType.Percent, 100),
            (warning, SizeType.Absolute, 34), (Theme.Row(close), SizeType.AutoSize, 0)));
    }

    private static (string Kind, string Parameter) Describe(MacroTrigger? trigger) => trigger?.Kind switch
    {
        TriggerKind.Shortcut => ("快捷键", new Hotkey(trigger.Modifiers, trigger.Key).ToString()),
        TriggerKind.Interval => ("固定间隔", $"每 {trigger.Seconds} 秒 · {trigger.TargetExe}"),
        TriggerKind.Daily => ("每天指定时间", $"{trigger.MinuteOfDay / 60:00}:{trigger.MinuteOfDay % 60:00} · {trigger.TargetExe}"),
        TriggerKind.Foreground => ("目标应用进入前台", trigger.TargetExe ?? ""),
        TriggerKind.Key => ("单键", DescribeRaw(Hotkey.KeyName(trigger.Key), trigger)),
        TriggerKind.MouseButton => ("鼠标键", DescribeRaw(MacroStep.ButtonName(trigger.Button), trigger)),
        _ => ("手动", "—"),
    };

    private static string DescribeRaw(string key, MacroTrigger trigger) => string.IsNullOrEmpty(trigger.TargetExe)
        ? $"{key} · {trigger.Mode}" : $"{key} · {trigger.Mode} · {trigger.TargetExe}";
}
