using System;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class MacroKeyPicker : TableLayoutPanel
{
    private readonly RadioButton single = new() { Text = "单键", AutoSize = true, Checked = true };
    private readonly RadioButton combination = new() { Text = "组合键", AutoSize = true };
    private readonly ComboBox group = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 142, AccessibleName = "按键类别",
    };
    private readonly ComboBox key = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 175, AccessibleName = "按键",
    };
    private readonly (Modifiers Flag, CheckBox Option)[] modifierOptions =
        [.. new[] { Modifiers.Ctrl, Modifiers.Shift, Modifiers.Alt, Modifiers.Win }
            .Select(flag => (flag, new CheckBox { Text = flag.ToString(), AutoSize = true,
                Margin = new Padding(0, 6, 7, 0), ForeColor = Theme.Text }))];

    internal MacroKeyPicker(Button capture)
    {
        Dock = DockStyle.Fill;
        AutoSize = true;
        ColumnCount = 1;
        RowCount = 3;
        Margin = Padding.Empty;
        var modes = Theme.Row(single, combination);
        modes.Margin = new Padding(0, 0, 0, 8);
        var modifiers = Theme.Row(modifierOptions.Select(option => (Control)option.Option).ToArray());
        modifiers.Visible = false;
        Controls.Add(modes, 0, 0);
        Controls.Add(Theme.Row(group, key, capture), 0, 1);
        Controls.Add(modifiers, 0, 2);
        combination.CheckedChanged += (_, _) =>
        {
            modifiers.Visible = IsCombination;
            ModeChanged?.Invoke();
        };

        group.Items.AddRange(MacroKeys.Groups.Select(item => (object)item.Name).ToArray());
        group.SelectedIndexChanged += (_, _) =>
        {
            key.Items.Clear();
            key.Items.Add("选择按键…");
            key.Items.AddRange(MacroKeys.Groups[group.SelectedIndex].Keys
                .Select(value => (object)Hotkey.KeyName(value)).ToArray());
            key.SelectedIndex = 0;
        };
        group.SelectedIndex = 0;
    }

    internal event Action? ModeChanged;
    internal bool IsCombination => combination.Checked;

    internal Hotkey Value
    {
        get
        {
            var modifiers = (Modifiers)0;
            if (IsCombination)
                foreach (var (flag, option) in modifierOptions)
                    if (option.Checked)
                        modifiers |= flag;

            var selected = key.SelectedIndex <= 0 ? Keys.None : MacroKeys.Groups[group.SelectedIndex].Keys[key.SelectedIndex - 1];
            return new Hotkey(modifiers, selected);
        }
        set
        {
            var selected = MacroKeys.Normalize(value.Key);
            int index = Array.FindIndex(MacroKeys.Groups, item => Array.IndexOf(item.Keys, selected) >= 0);
            if (index >= 0)
            {
                group.SelectedIndex = index;
                key.SelectedIndex = Array.IndexOf(MacroKeys.Groups[index].Keys, selected) + 1;
            }
            else
                key.SelectedIndex = 0;

            single.Checked = value.Modifiers == 0;
            combination.Checked = value.Modifiers != 0;
            foreach (var (flag, option) in modifierOptions)
                option.Checked = (value.Modifiers & flag) != 0;
        }
    }
}
