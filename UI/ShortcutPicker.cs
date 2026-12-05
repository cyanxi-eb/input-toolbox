using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class ChordPicker : FlowLayoutPanel
{
    private readonly CheckBox ctrl = Modifier("Ctrl");
    private readonly CheckBox alt = Modifier("Alt");
    private readonly CheckBox shift = Modifier("Shift");
    private readonly CheckBox win = Modifier("Win");
    private readonly ComboBox key = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 88, AccessibleName = "主键",
        Margin = new Padding(5, 3, 10, 0),
    };
    private readonly Keys[] supported;

    internal ChordPicker(Keys[] supported, bool modifiers = true)
    {
        this.supported = supported;
        AutoSize = true;
        WrapContents = false;
        Margin = Padding.Empty;
        key.Items.AddRange(supported.Select(item => (object)Hotkey.KeyName(item)).ToArray());
        Controls.AddRange([ctrl, alt, shift, win, key]);
        ctrl.Visible = alt.Visible = shift.Visible = win.Visible = modifiers;
        key.SelectedIndex = 0;
    }

    internal Hotkey Value
    {
        get
        {
            Modifiers modifiers = 0;
            if (ctrl.Checked) modifiers |= Modifiers.Ctrl;
            if (alt.Checked) modifiers |= Modifiers.Alt;
            if (shift.Checked) modifiers |= Modifiers.Shift;
            if (win.Checked) modifiers |= Modifiers.Win;
            return new Hotkey(modifiers, supported[key.SelectedIndex]);
        }
        set
        {
            ctrl.Checked = value.Modifiers.HasFlag(Modifiers.Ctrl);
            alt.Checked = value.Modifiers.HasFlag(Modifiers.Alt);
            shift.Checked = value.Modifiers.HasFlag(Modifiers.Shift);
            win.Checked = value.Modifiers.HasFlag(Modifiers.Win);
            key.SelectedIndex = Math.Max(0, Array.IndexOf(supported, value.Key));
        }
    }

    private static CheckBox Modifier(string label) => new()
    {
        Text = label, AutoSize = true, Margin = new Padding(0, 6, 7, 0), ForeColor = Theme.Text,
    };
}

internal sealed class ShortcutPicker : Panel
{
    internal const int CardHeight = 118;
    private readonly ChordPicker picker = new(Hotkey.AvailableKeys);
    private readonly Label title = Theme.Label("全局快捷键", 11, bold: true);

    internal ShortcutPicker()
    {
        Dock = DockStyle.Fill;
        var save = Theme.Button("保存快捷键");
        save.Click += (_, _) => SaveRequested?.Invoke(picker.Value);
        Controls.Add(Theme.Card(Theme.Stack(Padding.Empty,
            (title, SizeType.AutoSize, 0),
            (Theme.Row(picker, save), SizeType.AutoSize, 0))));
    }

    internal event Action<Hotkey>? SaveRequested;

    internal void ShowShortcut(Hotkey? shortcut) => title.Text = shortcut is Hotkey active
        ? $"全局快捷键 · {active}" : "全局快捷键 · 未启用";

    internal void SelectShortcut(Hotkey shortcut) => picker.Value = shortcut;
}
