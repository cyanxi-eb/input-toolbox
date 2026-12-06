using System;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class ShortcutPicker : Panel
{
    internal const int CardHeight = 106;
    private readonly TriggerBindingPicker picker = new();
    private readonly Label feedback = Theme.Label("");

    internal ShortcutPicker()
    {
        Dock = DockStyle.Fill;
        var save = Theme.Button("保存", primary: true);
        feedback.ForeColor = Theme.Muted;
        feedback.Margin = new Padding(0, 5, 0, 0);
        save.Click += (_, _) => feedback.Text = picker.Value is { } binding && SaveRequested is { } update
            ? update(binding) : "请先录入按键。";
        picker.SelectionChanged += () => feedback.Text = "";
        Controls.Add(Theme.Card(Theme.Stack(Padding.Empty,
            (picker, SizeType.AutoSize, 0),
            (Theme.Row(save, feedback), SizeType.AutoSize, 0))));
    }

    internal Func<TriggerBinding, string>? SaveRequested { get; set; }
    internal void ShowBinding(TriggerBinding binding) => picker.Value = binding;
}
