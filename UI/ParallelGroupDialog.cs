using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper;

/// <summary>
/// Edits one parallel group as 2–8 lanes of ordinary steps. Lane steps reuse
/// <see cref="MacroStepDialog"/> with an explicit kind list, so a lane can never
/// contain a nested group, Launch or AI step (the recipe validator forbids all
/// three). Saving runs both checks the ticket asks for and keeps the dialog open
/// with the error in red when either one fails.
/// </summary>
internal sealed class ParallelGroupDialog : Form
{
    private static readonly ActionKind[] LaneKinds =
    [
        ActionKind.Keys, ActionKind.KeyDown, ActionKind.KeyUp, ActionKind.Click,
        ActionKind.MouseDown, ActionKind.MouseUp, ActionKind.Move, ActionKind.Wheel,
        ActionKind.Drag, ActionKind.Text, ActionKind.Wait, ActionKind.LoopStart, ActionKind.LoopEnd,
    ];

    private readonly ListBox laneList = new()
    {
        Dock = DockStyle.Fill, IntegralHeight = false, AccessibleName = "并行轨",
    };
    private readonly ListBox stepList = new()
    {
        Dock = DockStyle.Fill, IntegralHeight = false, AccessibleName = "轨内动作",
    };
    private readonly Label laneTitle = Theme.Label("", 10, bold: true);
    private readonly Label hint = new()
    {
        AutoSize = false, Dock = DockStyle.Fill, ForeColor = Theme.Muted,
        TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false,
    };
    private readonly Button addLane = Theme.Button("添加轨");
    private readonly Button removeLane = Theme.Button("删除轨");
    private readonly Button addStep = Theme.Button("加动作", primary: true);
    private readonly Button editStep = Theme.Button("编辑");
    private readonly Button removeStep = Theme.Button("删除");
    private readonly Button up = Theme.Button("上移");
    private readonly Button down = Theme.Button("下移");
    private readonly string unit;
    private readonly List<List<MacroStep>> lanes;
    private int current;
    private bool syncing;

    internal ParallelGroupDialog(MacroStep? original, string unit)
    {
        this.unit = unit;
        lanes = original?.Lanes?.Select(lane => lane.ToList()).ToList() ?? [new(), new()];
        while (lanes.Count < 2)
            lanes.Add([]);
        if (lanes.Count > 8)
            lanes.RemoveRange(8, lanes.Count - 8);

        Text = original is null ? "添加并行组" : "编辑并行组";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(760, 540);
        BackColor = Theme.Surface;
        Font = Theme.UiFont(9.5f);

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty,
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.Controls.Add(Theme.Stack(new Padding(0, 0, 14, 0),
            (Theme.Label("轨", 10, bold: true), SizeType.AutoSize, 0),
            (laneList, SizeType.Percent, 100),
            (Theme.Row(addLane, removeLane), SizeType.AutoSize, 0)), 0, 0);
        body.Controls.Add(Theme.Stack(Padding.Empty,
            (laneTitle, SizeType.AutoSize, 0),
            (stepList, SizeType.Percent, 100),
            (Theme.Row(addStep, editStep, removeStep, up, down), SizeType.AutoSize, 0)), 1, 0);

        var save = Theme.Button("保存", primary: true);
        var cancel = Theme.Button("取消");
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;

        laneList.SelectedIndexChanged += (_, _) =>
        {
            if (syncing)
                return;
            current = Math.Max(0, laneList.SelectedIndex);
            ClearHint();
            RefreshSteps();
        };
        addLane.Click += (_, _) => AddLane();
        removeLane.Click += (_, _) => RemoveLane();
        addStep.Click += (_, _) => AddStep();
        editStep.Click += (_, _) => EditStep();
        removeStep.Click += (_, _) => RemoveStep();
        up.Click += (_, _) => MoveStep(-1);
        down.Click += (_, _) => MoveStep(1);
        stepList.DoubleClick += (_, _) => EditStep();
        stepList.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete) { RemoveStep(); e.Handled = true; }
            else if (e.KeyCode == Keys.Enter) { EditStep(); e.Handled = true; }
        };
        stepList.SelectedIndexChanged += (_, _) =>
        {
            if (!syncing)
                RefreshButtons();
        };
        save.Click += (_, _) => Save();

        Controls.Add(Theme.Stack(new Padding(18),
            (body, SizeType.Percent, 100),
            (hint, SizeType.Absolute, 36),
            (Theme.Row(save, cancel), SizeType.AutoSize, 0)));

        ClearHint();
        RefreshLanes();
        ActiveControl = laneList;
    }

    internal MacroStep? Result { get; private set; }

    internal IReadOnlyList<List<MacroStep>> Lanes => lanes;

    private int TotalSteps => lanes.Sum(lane => lane.Count);

    internal void AddLane()
    {
        ClearHint();
        if (lanes.Count >= 8)
        {
            ShowError("一个并行组最多 8 条轨。");
            return;
        }
        lanes.Add([]);
        current = lanes.Count - 1;
        RefreshLanes();
    }

    internal void RemoveLane()
    {
        ClearHint();
        if (lanes.Count <= 1)
        {
            ShowError("并行组至少需要 1 条轨，保存时会校验 2–8 条。");
            return;
        }
        lanes.RemoveAt(current);
        current = Math.Min(current, lanes.Count - 1);
        RefreshLanes();
    }

    internal void AppendStep(int laneIndex, MacroStep step)
    {
        if (laneIndex < 0 || laneIndex >= lanes.Count)
            return;
        lanes[laneIndex].Add(step);
        current = laneIndex;
        RefreshLanes();
    }

    internal MacroStep BuildGroup() => new()
    {
        Kind = ActionKind.Parallel,
        Lanes = lanes.Select(lane => lane.ToList()).ToList(),
    };

    internal static string? ValidateGroup(MacroStep? group) => new MacroRecipe
    {
        Name = "并行组",
        Steps = group is null ? [] : [group],
    }.Validate();

    private void AddStep()
    {
        ClearHint();
        if (current < 0 || current >= lanes.Count)
            return;
        if (lanes[current].Count >= 200)
        {
            ShowError($"第 {current + 1} 轨已有 200 个动作，不能再加。");
            return;
        }
        if (TotalSteps >= 1000)
        {
            ShowError("一个并行组最多 1000 个动作。");
            return;
        }
        using var dialog = new MacroStepDialog(null, ActionKind.Keys, unit, LaneKinds);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result is not MacroStep step)
            return;
        int index = stepList.SelectedIndex >= 0 ? stepList.SelectedIndex + 1 : lanes[current].Count;
        lanes[current].Insert(index, step);
        RefreshLanes();
        stepList.SelectedIndex = index;
    }

    private void EditStep()
    {
        ClearHint();
        int index = stepList.SelectedIndex;
        if (current < 0 || current >= lanes.Count || index < 0 || index >= lanes[current].Count)
            return;
        var original = lanes[current][index];
        using var dialog = new MacroStepDialog(original, original.Kind, unit, LaneKinds);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result is not MacroStep step)
            return;
        lanes[current][index] = step;
        RefreshSteps();
        stepList.SelectedIndex = index;
    }

    private void RemoveStep()
    {
        ClearHint();
        int index = stepList.SelectedIndex;
        if (current < 0 || current >= lanes.Count || index < 0 || index >= lanes[current].Count)
            return;
        lanes[current].RemoveAt(index);
        RefreshLanes();
        if (lanes[current].Count > 0)
            stepList.SelectedIndex = Math.Min(index, lanes[current].Count - 1);
    }

    private void MoveStep(int delta)
    {
        ClearHint();
        int index = stepList.SelectedIndex;
        if (current < 0 || current >= lanes.Count || index < 0 || index >= lanes[current].Count)
            return;
        int target = index + delta;
        if (target < 0 || target >= lanes[current].Count)
            return;
        var lane = lanes[current];
        (lane[index], lane[target]) = (lane[target], lane[index]);
        RefreshSteps();
        stepList.SelectedIndex = target;
    }

    private void Save()
    {
        ClearHint();
        var group = BuildGroup();
        if (!group.IsValid())
        {
            ShowError("并行组的参数无效，请检查各轨动作。");
            return;
        }
        if (ValidateGroup(group) is string error)
        {
            ShowError(error);
            return;
        }
        Result = group;
        DialogResult = DialogResult.OK;
    }

    private void RefreshLanes()
    {
        syncing = true;
        laneList.Items.Clear();
        for (int i = 0; i < lanes.Count; i++)
            laneList.Items.Add($"轨 {i + 1} · {lanes[i].Count} 步");
        current = Math.Max(0, Math.Min(current, lanes.Count - 1));
        laneList.SelectedIndex = current;
        syncing = false;
        RefreshSteps();
    }

    private void RefreshSteps()
    {
        syncing = true;
        int keep = stepList.SelectedIndex;
        stepList.Items.Clear();
        if (current >= 0 && current < lanes.Count)
        {
            var lane = lanes[current];
            for (int i = 0; i < lane.Count; i++)
                stepList.Items.Add($"{i + 1}. {lane[i].TypeName} · {lane[i].Description}");
            if (lane.Count > 0)
                stepList.SelectedIndex = Math.Min(Math.Max(keep, 0), lane.Count - 1);
            laneTitle.Text = $"轨 {current + 1} · {lane.Count} / 200 步";
        }
        else
            laneTitle.Text = "";
        syncing = false;
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        int laneCount = current >= 0 && current < lanes.Count ? lanes[current].Count : 0;
        bool hasStep = stepList.SelectedIndex >= 0;
        addLane.Enabled = lanes.Count < 8;
        removeLane.Enabled = lanes.Count > 1;
        addStep.Enabled = laneCount < 200 && TotalSteps < 1000;
        editStep.Enabled = removeStep.Enabled = hasStep;
        up.Enabled = hasStep && stepList.SelectedIndex > 0;
        down.Enabled = hasStep && stepList.SelectedIndex < laneCount - 1;
    }

    private void ShowError(string message)
    {
        hint.ForeColor = Color.Firebrick;
        hint.Text = message;
    }

    private void ClearHint()
    {
        hint.ForeColor = Theme.Muted;
        hint.Text = "每轨 1–200 个动作，整组最多 1000 步；保存时按 2–8 条轨校验。";
    }
}
