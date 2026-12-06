using System;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class TriggerBindingPicker : FlowLayoutPanel
{
    private readonly TextBox display = new() { ReadOnly = true, Width = 208, AccessibleName = "已选择的快捷键",
        Margin = new Padding(0, 4, 8, 0) };
    private readonly ContextMenuStrip choices = new();
    private TriggerBinding? value;

    internal TriggerBindingPicker()
    {
        Dock = DockStyle.Fill;
        AutoSize = true;
        WrapContents = false;
        Margin = Padding.Empty;
        var record = Theme.Button("录入按键");
        var select = Theme.Button("选择 ▾");
        Controls.AddRange([display, record, select]);

        var buttons = Enum.GetValues(typeof(TriggerButton)).Cast<TriggerButton>().ToArray();
        AddChoices("鼠标键与滚轮", buttons.Where(button => !TriggerInput.IsG502(button))
            .Select(button => new TriggerBinding(Keys.None, button: button)).ToArray());
        AddChoices("罗技 G502 HERO", buttons.Where(TriggerInput.IsG502)
            .Select(button => new TriggerBinding(Keys.None, button: button)).ToArray());
        foreach (var (name, keys) in MacroKeys.Groups)
            AddChoices(name, keys.Select(key => new TriggerBinding(key)).ToArray());

        select.Click += (_, _) => choices.Show(select, new System.Drawing.Point(0, select.Height));
        record.Click += (_, _) =>
        {
            using var dialog = new TriggerCaptureDialog();
            if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
                Value = dialog.Result;
        };
        UpdateDisplay();
    }

    internal event Action? SelectionChanged;
    internal TriggerBinding? Value
    {
        get => value;
        set
        {
            this.value = value;
            UpdateDisplay();
            SelectionChanged?.Invoke();
        }
    }

    private void AddChoices(string label, TriggerBinding[] bindings)
    {
        var category = new ToolStripMenuItem(label);
        foreach (var binding in bindings)
            category.DropDownItems.Add(binding.ToString(), null, (_, _) => Value = binding);
        choices.Items.Add(category);
    }

    private void UpdateDisplay() => display.Text = value?.ToString() ?? "未设置快捷键";

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            choices.Dispose();
        base.Dispose(disposing);
    }
}
