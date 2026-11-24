using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class MacroPage : UserControl
{
    private readonly MacroLibrary storage = new();
    private readonly List<MacroRecipe> library;
    private readonly ComboBox presets = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 145, AccessibleName = "已保存的宏",
    };
    private readonly TextBox name = new() { Width = 130, MaxLength = 100, AccessibleName = "宏名称" };
    private readonly ListView stepsView = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
        HeaderStyle = ColumnHeaderStyle.Nonclickable, HideSelection = false, AccessibleName = "宏步骤",
        BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 10, 0, 12),
    };
    private readonly Button play = Theme.Button("运行宏", primary: true);
    private readonly Button edit = Theme.Button("编辑");
    private readonly Button remove = Theme.Button("移除步骤");
    private readonly Button up = Theme.Button("上移");
    private readonly Button down = Theme.Button("下移");
    private readonly Button delete = Theme.Button("删除宏");
    private readonly Label state = Theme.Label("");
    private List<MacroStep> steps = [];
    private Guid? activeId;
    private bool loading;
    private bool dirty;
    private bool targetReady;

    internal readonly ShortcutPicker Shortcut = new();
    internal event Action<string>? StatusChanged;
    internal event Action? PlayRequested;
    internal MacroStep[] Steps => steps.ToArray();

    internal MacroPage()
    {
        library = storage.Load();
        var add = Theme.Button("添加动作");
        var create = Theme.Button("新建");
        var save = Theme.Button("保存宏");
        var title = Theme.Label("宏步骤", 11, bold: true);
        var macroName = Theme.Label("名称");
        macroName.Margin = new Padding(10, 6, 5, 0);
        state.ForeColor = Theme.Muted;
        state.Margin = new Padding(4, 7, 0, 0);
        stepsView.Columns.Add("顺序", 66);
        stepsView.Columns.Add("动作", 120);
        stepsView.Columns.Add("内容", 320);
        stepsView.Resize += (_, _) =>
            stepsView.Columns[2].Width = Math.Max(120, stepsView.ClientSize.Width - 208);

        var cards = Theme.Stack(Padding.Empty,
            (Theme.Card(Theme.Row(presets, create, delete, macroName, name, save)), SizeType.Absolute, 88),
            (Theme.Card(Theme.Stack(Padding.Empty,
                (title, SizeType.AutoSize, 0),
                (Theme.Row(add, edit, up, down, remove), SizeType.AutoSize, 0),
                (stepsView, SizeType.Percent, 100),
                (Theme.Row(play, state), SizeType.AutoSize, 0))), SizeType.Percent, 100),
            (Shortcut, SizeType.Absolute, ShortcutPicker.CardHeight));
        Controls.Add(cards);

        name.TextChanged += (_, _) => MarkDirty();
        presets.SelectedIndexChanged += (_, _) => ChangePreset();
        stepsView.SelectedIndexChanged += (_, _) => RefreshButtons();
        stepsView.DoubleClick += (_, _) => EditStep(replace: true);
        add.Click += (_, _) => EditStep(replace: false);
        edit.Click += (_, _) => EditStep(replace: true);
        up.Click += (_, _) => MoveStep(-1);
        down.Click += (_, _) => MoveStep(1);
        remove.Click += (_, _) =>
        {
            int index = SelectedStep;
            if (index < 0)
                return;
            steps.RemoveAt(index);
            MarkDirty();
            RefreshSteps(Math.Min(index, steps.Count - 1));
        };
        create.Click += (_, _) =>
        {
            if (ConfirmDiscard())
            {
                LoadDraft(null);
                name.Focus();
            }
        };
        save.Click += (_, _) => Save();
        delete.Click += (_, _) => Delete();
        play.Click += (_, _) => PlayRequested?.Invoke();
        PopulatePresets();
        LoadDraft(library.FirstOrDefault());
    }

    internal void SetTargetReady(bool ready)
    {
        targetReady = ready;
        RefreshButtons();
    }

    internal bool ConfirmDiscard() => !dirty || MessageBox.Show(this, "放弃当前未保存的修改？", "宏工作台",
        MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private int SelectedStep => stepsView.SelectedIndices.Count == 1 ? stepsView.SelectedIndices[0] : -1;

    private void MarkDirty()
    {
        if (!loading)
        {
            dirty = true;
            UpdateState();
        }
    }

    private void UpdateState()
    {
        state.Text = storage.ReadFailed ? "读取失败，原宏文件已保留。" : dirty ? "有未保存的修改" :
            activeId.HasValue ? "已保存" : "新建宏";
    }

    private void RefreshButtons()
    {
        int index = SelectedStep;
        play.Enabled = targetReady && steps.Count > 0;
        edit.Enabled = remove.Enabled = index >= 0;
        up.Enabled = index > 0;
        down.Enabled = index >= 0 && index < steps.Count - 1;
        delete.Enabled = activeId.HasValue;
    }

    private void RefreshSteps(int index = -1)
    {
        stepsView.BeginUpdate();
        stepsView.Items.Clear();
        for (int i = 0; i < steps.Count; i++)
            stepsView.Items.Add(new ListViewItem([(i + 1).ToString(), steps[i].TypeName, steps[i].Description]));
        if (index >= 0)
        {
            stepsView.Items[index].Selected = true;
            stepsView.Items[index].EnsureVisible();
        }
        stepsView.EndUpdate();
        RefreshButtons();
    }

    private void EditStep(bool replace)
    {
        int index = replace ? SelectedStep : steps.Count;
        if (index < 0)
            return;
        using var dialog = new MacroStepDialog(replace ? steps[index] : null);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result is not MacroStep step)
            return;
        if (replace)
            steps[index] = step;
        else
            steps.Add(step);
        MarkDirty();
        RefreshSteps(index);
    }

    private void MoveStep(int offset)
    {
        int index = SelectedStep;
        int destination = index + offset;
        if (index < 0 || destination < 0 || destination >= steps.Count)
            return;
        (steps[index], steps[destination]) = (steps[destination], steps[index]);
        MarkDirty();
        RefreshSteps(destination);
    }

    private void PopulatePresets()
    {
        loading = true;
        presets.Items.Clear();
        presets.Items.Add("新建宏");
        presets.Items.AddRange(library.ToArray());
        loading = false;
    }

    private void UpdateSelection()
    {
        presets.SelectedItem = (object?)library.Find(recipe => recipe.Id == activeId) ?? presets.Items[0];
    }

    private void ChangePreset()
    {
        if (loading)
            return;
        var selected = presets.SelectedItem as MacroRecipe;
        if (selected?.Id == activeId)
            return;
        if (ConfirmDiscard())
            LoadDraft(selected);
        else
        {
            loading = true;
            UpdateSelection();
            loading = false;
        }
    }

    private void LoadDraft(MacroRecipe? recipe)
    {
        loading = true;
        activeId = recipe?.Id;
        name.Text = recipe?.Name ?? "";
        steps = recipe?.Steps.ToList() ?? [];
        UpdateSelection();
        loading = false;
        dirty = false;
        UpdateState();
        RefreshSteps();
    }

    private void Save()
    {
        string title = name.Text.Trim();
        if (title.Length == 0 || steps.Count == 0)
        {
            StatusChanged?.Invoke("请填写宏名称并添加动作。");
            return;
        }
        var recipe = new MacroRecipe { Id = activeId ?? Guid.NewGuid(), Name = title, Steps = steps.ToList() };
        var updated = library.ToList();
        int index = updated.FindIndex(item => item.Id == recipe.Id);
        if (index < 0)
            updated.Add(recipe);
        else
            updated[index] = recipe;

        if (!Store(updated))
            return;
        LoadDraft(recipe);
        StatusChanged?.Invoke("宏已保存到本机。");
    }

    private void Delete()
    {
        if (activeId is not Guid id ||
            MessageBox.Show(this, "删除这个已保存的宏？", "宏工作台", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        if (!Store(library.Where(recipe => recipe.Id != id).ToList()))
            return;
        LoadDraft(null);
        StatusChanged?.Invoke("宏已删除。");
    }

    private bool Store(List<MacroRecipe> updated)
    {
        if (!storage.TrySave(updated))
        {
            StatusChanged?.Invoke("保存失败，原有宏文件已保留。");
            return false;
        }
        library.Clear();
        library.AddRange(updated);
        PopulatePresets();
        return true;
    }
}
