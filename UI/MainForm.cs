using System;
using System.Drawing;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class MainForm : Form
{
    private readonly QuickTextPage quickText = new() { Dock = DockStyle.Fill };
    private readonly MacroPage macros = new() { Dock = DockStyle.Fill, Visible = false };
    private readonly Playback playback = new();
    private readonly Label title = Theme.Label("快速输入", 26, bold: true);
    private readonly Label description = Theme.Label("把剪贴板文字作为键盘输入发送到目标窗口。", 11);
    private readonly Label targetLabel = Theme.Label("上一个窗口 · 尚未找到");
    private readonly Label status = Theme.Label("就绪");
    private readonly Button quickNav = NavButton("快速输入");
    private readonly Button macroNav = NavButton("宏工作台");
    private readonly WindowsInput.ForegroundHandler foregroundHandler;
    private readonly ShortcutBinding quickShortcut;
    private readonly ShortcutBinding macroShortcut;
    private InputTarget lastTarget;
    private IntPtr foregroundHook;

    internal MainForm()
    {
        Text = "输入工具箱";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10F);
        ForeColor = Theme.Text;
        BackColor = Theme.Background;
        ClientSize = new Size(930, 700);
        MinimumSize = new Size(870, 645);

        var product = Theme.Label("输入工具箱", 16, bold: true);
        product.ForeColor = Color.White;
        product.Margin = new Padding(3, 0, 0, 25);
        var sidebar = Theme.Stack(new Padding(17, 29, 17, 16),
            (product, SizeType.AutoSize, 0),
            (quickNav, SizeType.AutoSize, 0),
            (macroNav, SizeType.AutoSize, 0));
        sidebar.BackColor = Theme.Sidebar;

        title.Margin = new Padding(0, 0, 0, 3);
        description.ForeColor = Theme.Muted;
        description.Margin = new Padding(2, 0, 0, 17);
        var host = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        host.Controls.AddRange([quickText, macros]);

        targetLabel.AutoSize = status.AutoSize = false;
        targetLabel.Dock = status.Dock = DockStyle.Fill;
        targetLabel.AutoEllipsis = status.AutoEllipsis = true;
        targetLabel.UseMnemonic = status.UseMnemonic = false;
        targetLabel.TextAlign = status.TextAlign = ContentAlignment.MiddleLeft;
        targetLabel.ForeColor = Theme.Muted;
        status.ForeColor = Theme.Accent;
        var footer = Theme.Stack(new Padding(2, 9, 0, 0),
            (targetLabel, SizeType.Percent, 50), (status, SizeType.Percent, 50));

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 172));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.Controls.Add(sidebar, 0, 0);
        layout.Controls.Add(Theme.Stack(new Padding(27, 21, 27, 11),
            (title, SizeType.AutoSize, 0), (description, SizeType.AutoSize, 0),
            (host, SizeType.Percent, 100), (footer, SizeType.Absolute, 65)), 1, 0);
        Controls.Add(layout);

        quickNav.Click += (_, _) => ShowPage(showMacros: false);
        macroNav.Click += (_, _) => ShowPage(showMacros: true);
        ShowPage(showMacros: false);

        quickShortcut = new ShortcutBinding(this, quickText.Shortcut, "Hotkey", Hotkey.Default, 1, SendQuickText);
        macroShortcut = new ShortcutBinding(this, macros.Shortcut, "MacroHotkey", Hotkey.MacroDefault, 3, RunMacro);
        quickText.ApplyRequested += () => SendQuickText(Keys.None);
        quickText.StatusChanged += SetStatus;
        macros.PlayRequested += () => RunMacro(Keys.None);
        macros.StatusChanged += SetStatus;
        playback.StatusChanged += SetStatus;

        foregroundHandler = (_, _, window, _, _, _, _) => RememberWindow(window);
        RememberWindow(WindowsInput.GetForegroundWindow());
        Shown += (_, _) =>
        {
            foregroundHook = WindowsInput.WatchForeground(foregroundHandler);
            quickShortcut.RegisterInitial();
            macroShortcut.RegisterInitial();
            if (foregroundHook == IntPtr.Zero)
                SetStatus("无法跟踪上一个窗口。可切到目标后按快捷键。");
            else
                RefreshTargets();
        };
    }

    private static Button NavButton(string label)
    {
        var button = Theme.Button(label);
        button.Dock = DockStyle.Fill;
        button.TextAlign = ContentAlignment.MiddleLeft;
        button.MinimumSize = new Size(0, 44);
        button.Margin = new Padding(0, 0, 0, 8);
        return button;
    }

    private void ShowPage(bool showMacros)
    {
        quickText.Visible = !showMacros;
        macros.Visible = showMacros;
        title.Text = showMacros ? "宏工作台" : "快速输入";
        description.Text = showMacros ? "按顺序编排键盘、鼠标和等待动作。" : "把剪贴板文字作为键盘输入发送到目标窗口。";
        SetNav(quickNav, !showMacros);
        SetNav(macroNav, showMacros);
    }

    private static void SetNav(Button button, bool selected)
    {
        button.BackColor = selected ? Color.FromArgb(41, 63, 105) : Theme.Sidebar;
        button.ForeColor = selected ? Color.White : Color.FromArgb(200, 212, 232);
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(34, 51, 84);
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData) =>
        (quickText.Visible && quickText.HandlePaste(keyData)) || base.ProcessCmdKey(ref message, keyData);

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WindowsInput.HotkeyMessage)
        {
            int id = message.WParam.ToInt32();
            if (quickShortcut?.TryRun(id) == true || macroShortcut?.TryRun(id) == true)
                return;
        }
        base.WndProc(ref message);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !macros.ConfirmDiscard())
            e.Cancel = true;
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        playback.Dispose();
        quickShortcut.Unregister();
        macroShortcut.Unregister();
        if (foregroundHook != IntPtr.Zero)
            WindowsInput.UnhookWinEvent(foregroundHook);
        base.OnFormClosed(e);
    }

    private void SendQuickText(Keys trigger)
    {
        string text = quickText.Contents;
        MacroStep[] steps = text.Length == 0 ? [] : [new MacroStep { Kind = ActionKind.Text, Text = text }];
        Start(steps, trigger, pinFocus: true);
    }

    private void RunMacro(Keys trigger) => Start(macros.Steps, trigger, pinFocus: false);

    private void Start(MacroStep[] steps, Keys trigger, bool pinFocus)
    {
        if (!Enabled)
            return;

        bool restore = trigger == Keys.None;
        InputTarget target = restore ? lastTarget : WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow());
        playback.Start(target, restore ? Handle : IntPtr.Zero, trigger, steps, pinFocus);
    }

    private void RememberWindow(IntPtr window)
    {
        InputTarget target = WindowsInput.TargetFromWindow(window);
        if (target.Process == 0 || target.Process == WindowsInput.GetCurrentProcessId()
            || WindowsInput.IsDesktopSwitcher(window))
            return;

        lastTarget = target;
        targetLabel.Text = $"上一个窗口 · {WindowsInput.WindowTitle(window)}";
        RefreshTargets();
    }

    private void SetStatus(string message)
    {
        status.Text = message;
        RefreshTargets();
    }

    private void RefreshTargets()
    {
        bool ready = foregroundHook != IntPtr.Zero && lastTarget.Window != IntPtr.Zero && !playback.IsRunning;
        quickText.SetTargetReady(ready);
        macros.SetTargetReady(ready);
    }

    private sealed class ShortcutBinding
    {
        private readonly MainForm owner;
        private readonly ShortcutPicker picker;
        private readonly string setting;
        private readonly Hotkey initial;
        private readonly int firstId;
        private readonly Action<Keys> run;
        private Hotkey active;
        private int id;

        internal ShortcutBinding(MainForm owner, ShortcutPicker picker, string setting,
            Hotkey fallback, int firstId, Action<Keys> run)
        {
            this.owner = owner;
            this.picker = picker;
            this.setting = setting;
            this.firstId = firstId;
            this.run = run;
            initial = Hotkey.Load(setting, fallback);
            picker.SelectShortcut(initial);
            picker.SaveRequested += shortcut => Update(shortcut, save: true);
        }

        internal void RegisterInitial() => Update(initial, save: false);

        internal bool TryRun(int identifier)
        {
            if (id == 0 || id != identifier)
                return false;
            run(active.Key);
            return true;
        }

        internal void Unregister()
        {
            if (id != 0)
                WindowsInput.UnregisterHotKey(owner.Handle, id);
        }

        private void Update(Hotkey shortcut, bool save)
        {
            if (shortcut.Modifiers == 0)
            {
                owner.SetStatus("请至少选择一个修饰键。");
                return;
            }

            if (id == 0 || !active.Matches(shortcut))
            {
                int next = id == firstId ? firstId + 1 : firstId;
                if (!WindowsInput.RegisterShortcut(owner.Handle, next, shortcut))
                {
                    picker.ShowShortcut(id == 0 ? null : active);
                    owner.SetStatus($"无法注册 {shortcut}，可能已被占用。");
                    return;
                }
                Unregister();
                id = next;
                active = shortcut;
            }
            picker.ShowShortcut(active);
            if (save)
                owner.SetStatus(shortcut.TrySave(setting) ? "快捷键已保存。" : "快捷键已生效，保存设置失败。");
        }
    }
}
