using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace KeyboardTyper;

internal sealed class MainForm : Form
{
    private readonly MacroPage macros;
    private readonly CommandPage commands;
    private readonly WorkspaceStorage workspaceStorage;
    private readonly RunHistoryStore historyStore;
    private readonly string dataDirectory;
    private readonly MacroRuntimeManager runtime;
    private bool watchingPower;
    private readonly RunLedger runs = new();
    private readonly ControlService control;
    private readonly Label targetLabel = Theme.Label("上一个窗口 · 尚未找到");
    private readonly Label status = Theme.Label("就绪");
    private readonly Queue<RunHistoryEntry> history = new();
    private readonly WindowsInput.ForegroundHandler foregroundHandler;
    private readonly ShortcutBinding quickShortcut;
    private readonly ShortcutBinding macroShortcut;
    private readonly Form shortcutWindow;
    private MacroTriggers? triggers;
    private int triggerShortcutFailures;
    private LocalControlServer? localServer;
    private readonly Dictionary<Guid, WorkbenchRun> programMacros = [];
    private InputTarget lastTarget;
    private InputTarget programTarget;
    private const int EmergencyId = 5;
    private bool emergencyRegistered;
    private IntPtr foregroundHook;

    internal MainForm(bool watchDesktop = true, MacroLibrary? library = null, CommandLibrary? commandLibrary = null,
        ServerLibrary? serverLibrary = null, InputBroker? inputBroker = null)
    {
        library ??= new MacroLibrary();
        runtime = new MacroRuntimeManager(inputBroker);
        workspaceStorage = new WorkspaceStorage(library.DirectoryPath);
        historyStore = new RunHistoryStore(library.DirectoryPath);
        dataDirectory = library.DirectoryPath;
        commandLibrary ??= new CommandLibrary(library.DirectoryPath);
        serverLibrary ??= new ServerLibrary(library.DirectoryPath);
        macros = new MacroPage(library) { Dock = DockStyle.Fill };
        commands = new CommandPage(commandLibrary, serverLibrary) { Visible = false };
        runs.Servers = commands.FindServer;
        control = new ControlService(() => commands.Saved, () => macros.SavedSchemes, runs, StartProgramMacro);
        Text = "输入工具箱";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10F);
        ForeColor = Theme.Text;
        BackColor = Theme.Background;
        ClientSize = new Size(1110, 690);
        MinimumSize = new Size(870, 570);

        var title = Theme.Label("宏工作台", 21, bold: true);
        title.Margin = new Padding(0, 0, 20, 10);
        var macroTab = Theme.Button("宏工作台");
        var commandTab = Theme.Button("命令工作台");
        var dataButton = Theme.Button("数据 ▾");
        var settingsButton = Theme.Button("设置");
        var aboutButton = Theme.Button("关于");
        var dataMenu = new ContextMenuStrip();
        dataMenu.Items.Add("导入数据…", null, (_, _) => ImportData());
        dataMenu.Items.Add("导出数据…", null, (_, _) => ExportData());
        dataButton.Click += (_, _) => dataMenu.Show(dataButton, new Point(0, dataButton.Height));
        aboutButton.Click += (_, _) => ShowAbout();
        dataButton.Disposed += (_, _) => dataMenu.Dispose();
        var header = Theme.Row(title, macroTab, commandTab, dataButton, settingsButton, aboutButton);
        var storedHistory = historyStore.Load();
        foreach (var item in storedHistory)
            history.Enqueue(item);
        var workspace = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var settingsPage = new SettingsPage(ApplySettings, SetStatus) { Visible = false };
        workspace.Controls.AddRange([macros, commands, settingsPage]);
        void ShowCommands(bool show)
        {
            settingsPage.Visible = false;
            macros.Visible = !show;
            commands.Visible = show;
            title.Text = show ? "命令工作台" : "宏工作台";
            macroTab.BackColor = show ? Color.White : Theme.AccentLight;
            commandTab.BackColor = show ? Theme.AccentLight : Color.White;
            settingsButton.BackColor = Color.White;
        }
        ShowCommands(false);
        macroTab.Click += (_, _) => ShowCommands(false);
        commandTab.Click += (_, _) => ShowCommands(true);
        settingsButton.Click += (_, _) =>
        {
            macros.Visible = commands.Visible = false;
            settingsPage.SetAbout(dataDirectory, quickShortcut?.Configured.ToString() ?? Hotkey.Default.ToString());
            settingsPage.RefreshRecent();
            settingsPage.Visible = true;
            settingsPage.BringToFront();
            title.Text = "设置";
            macroTab.BackColor = commandTab.BackColor = Color.White;
            settingsButton.BackColor = Theme.AccentLight;
        };

        targetLabel.AutoSize = status.AutoSize = false;
        targetLabel.Dock = status.Dock = DockStyle.Fill;
        targetLabel.AutoEllipsis = status.AutoEllipsis = true;
        targetLabel.UseMnemonic = status.UseMnemonic = false;
        targetLabel.TextAlign = status.TextAlign = ContentAlignment.MiddleLeft;
        targetLabel.Margin = status.Margin = new Padding(0, 0, 12, 0);
        targetLabel.ForeColor = Theme.Muted;
        status.ForeColor = Theme.Accent;
        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(2, 4, 0, 0),
            ColumnCount = 2, RowCount = 1,
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        footer.Controls.Add(targetLabel, 0, 0);
        footer.Controls.Add(status, 1, 0);

        Controls.Add(Theme.Stack(new Padding(20, 16, 20, 10),
            (header, SizeType.AutoSize, 0),
            (workspace, SizeType.Percent, 100), (footer, SizeType.Absolute, 34)));

        var quickPicker = new ShortcutPicker();
        var macroPicker = new ShortcutPicker();
        shortcutWindow = CreateShortcutWindow(quickPicker, macroPicker);
        quickShortcut = new ShortcutBinding(this, quickPicker, "Hotkey", Hotkey.Default, 1, SendQuickText);
        macroShortcut = new ShortcutBinding(this, macroPicker, "MacroHotkey", Hotkey.MacroDefault, 3,
            key =>
            {
                var macro = macros.Current;
                if (macro.Enabled)
                    Start(macro, key, previous: false);
            });
        macros.PlayRequested += () => Start(macros.Current, Keys.None, previous: true);
        macros.StopRequested += () =>
        {
            runtime.StopAll();
            triggers?.DiscardPendingInput();
        };
        macros.StopCurrentRequested += id => runtime.StopRun(id);
        macros.StatusChanged += SetStatus;
        macros.ShortcutSettingsRequested += () => shortcutWindow.ShowDialog(this);
        macros.WorkspaceChanged += ConfigureTriggers;
        macros.LogRequested += ShowHistory;
        macros.PreflightRequested += PreflightMacro;
        runtime.Sync = this;
        runtime.StatusChanged += SetStatus;
        runtime.DriftCorrected += Record;
        runtime.ProgressChanged += macros.SetProgress;
        runtime.Finished += Record;
        runtime.Completed += CompleteProgramMacro;
        commands.Report += SetStatus;
        commands.FillRequested += (label, text) => Start(new MacroRecipe
        {
            Name = label, Steps = [new MacroStep { Kind = ActionKind.Text, Text = text }],
        }, Keys.None, previous: true, pinFocus: true);
        commands.RunRequested += RunCommandFromUi;
        commands.InterfaceRequested += SetInterface;
        commands.BindRequested += BindProgramTarget;
        runs.Changed += ObserveRun;

        foregroundHandler = (_, _, window, _, _, _, _) => RememberWindow(window);
        if (watchDesktop)
        {
            RememberWindow(WindowsInput.GetForegroundWindow());
            Shown += (_, _) =>
            {
                foregroundHook = WindowsInput.WatchForeground(foregroundHandler);
                triggers = new MacroTriggers(Handle, () => Enabled,
                    (macro, key) => Start(macro, key, previous: false, source: macro.Trigger?.Kind switch
                    {
                        TriggerKind.Key => "单键触发",
                        TriggerKind.MouseButton => "鼠标触发",
                        TriggerKind.Interval => "定间隔触发",
                        TriggerKind.Daily => "每日触发",
                        TriggerKind.Foreground => "前台应用触发",
                        _ => "方案快捷键",
                    }), Record,
                    runtime.FindRunId, (macroId, runId) => runtime.StopRun(macroId, runId));
                emergencyRegistered = WindowsInput.RegisterShortcut(Handle, EmergencyId, new Hotkey(Modifiers.Ctrl | Modifiers.Alt, Keys.Q));
                quickShortcut.SetArmed(true);
                if (AppSettings.Current.AutoArmTriggers)
                    macros.SetTriggersArmed(true);
                ConfigureTriggers();
                if (macros.SavedSchemes.Select(scheme => MacroTrigger.ValidateTriggers(scheme.Macros))
                    .FirstOrDefault(conflict => conflict != null) is string warning)
                    SetStatus(warning);
                else if (!emergencyRegistered)
                    SetStatus("急停键 Ctrl+Alt+Q 被占用，运行时可按住 Esc 停止。");
                else if (foregroundHook == IntPtr.Zero)
                    SetStatus("无法跟踪上一个窗口。可切到目标后按快捷键。");
            };
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            watchingPower = true;
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            runtime.NotifyResumed();
    }

    private void UnwatchPower()
    {
        if (!watchingPower)
            return;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        watchingPower = false;
    }

    private void ShowAbout()
    {
        using var dialog = new AboutDialog(dataDirectory, quickShortcut.Configured.ToString());
        dialog.ShowDialog(this);
    }

    private void ApplySettings()
    {
        runtime.ConfigureSettings();
        bool needsTrim = history.Count > AppSettings.Current.HistoryLimit;
        while (history.Count > AppSettings.Current.HistoryLimit)
            history.Dequeue();
        SetStatus(needsTrim && !historyStore.Save(history)
            ? "设置已保存，运行历史暂未能写入磁盘。"
            : "设置已保存。");
    }

    private WorkspaceData SavedData() => new()
    {
        Macros = macros.SavedWorkspace, Commands = commands.Saved.ToList(), Servers = commands.SavedServers.ToList(),
    };

    private bool CanTransferData()
    {
        if (!macros.LoadFailed && !commands.LoadFailed)
            return true;
        SetStatus("本机数据读取失败，已保留原文件。");
        return false;
    }

    private const string DataFilter = "输入工具箱数据 (*.inputtoolbox.json)|*.inputtoolbox.json|JSON 文件 (*.json)|*.json";

    private void ExportData()
    {
        if (!CanTransferData())
            return;
        using var dialog = new SaveFileDialog
        {
            Title = "导出已保存的数据（JSON 可直接读取）", Filter = DataFilter,
            FileName = "InputToolbox.inputtoolbox.json", DefaultExt = "inputtoolbox.json",
            AddExtension = true, SupportMultiDottedExtensions = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        try
        {
            WorkspaceArchive.Export(dialog.FileName, SavedData());
            SetStatus("数据已导出，SSH 密码留在本机。");
        }
        catch (Exception error) when (MacroLibrary.IsStorageError(error) || error is FormatException)
        {
            SetStatus("导出失败，请检查保存位置是否可写。");
        }
    }

    private void ImportData()
    {
        if (!CanTransferData())
            return;
        using var dialog = new OpenFileDialog
        {
            Title = "导入数据", Filter = DataFilter, SupportMultiDottedExtensions = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        try
        {
            var merged = WorkspaceArchive.Merge(SavedData(), WorkspaceArchive.Import(dialog.FileName));
            if (merged.Schemes + merged.Macros + merged.Commands + merged.Servers == 0)
            {
                SetStatus("没有需要导入的新条目。");
                return;
            }
            if (!workspaceStorage.Save(merged.Data))
            {
                SetStatus("导入失败，原数据已保留。");
                return;
            }
            macros.ApplyImportedData(merged.Data.Macros);
            commands.ApplyImportedData(merged.Data.Commands, merged.Data.Servers);
            SetStatus(macros.SavedSchemes.Select(scheme => MacroTrigger.ValidateTriggers(scheme.Macros))
                .FirstOrDefault(conflict => conflict != null) ??
                $"已导入：{merged.Schemes} 个宏方案、{merged.Macros} 个宏、{merged.Commands} 条命令、{merged.Servers} 个服务器方案。");
        }
        catch (FormatException error)
        {
            SetStatus(error.Message);
        }
        catch (Exception error) when (MacroLibrary.IsStorageError(error))
        {
            SetStatus("无法读取导入文件，原数据已保留。");
        }
    }

    private Form CreateShortcutWindow(ShortcutPicker quick, ShortcutPicker macro)
    {
        var window = new Form { Text = "快捷键", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(500, 390), FormBorderStyle = FormBorderStyle.FixedDialog, Font = Font,
            BackColor = Theme.Background, ShowInTaskbar = false, MinimizeBox = false, MaximizeBox = false };
        window.Controls.Add(Theme.Stack(new Padding(18),
            (Theme.Label("临时文字", 12, true), SizeType.AutoSize, 0),
            (quick, SizeType.Absolute, ShortcutPicker.CardHeight),
            (Theme.Label("当前宏", 12, true), SizeType.AutoSize, 0),
            (macro, SizeType.Absolute, ShortcutPicker.CardHeight),
            (Theme.Label("全局急停　Ctrl+Alt+Q"), SizeType.AutoSize, 0)));
        return window;
    }

    private void ConfigureTriggers()
    {
        if (triggers is null)
            return;
        bool armed = macros.TriggersArmed;
        macroShortcut.SetArmed(armed);
        triggerShortcutFailures = triggers.Configure(macros.ArmedRecipes, armed);
        if (macros.TriggerConflict is string warning)
            SetStatus(warning);
        else if (triggerShortcutFailures > 0)
            SetStatus(TriggerShortcutWarning);
        else if (triggers.HooksFailed)
            SetStatus(HookFailure);
        else if (!armed)
            SetStatus("触发器总开关已关闭，单键、鼠标键和方案快捷键不响应。");
    }

    private void RunCommandFromUi(CommandEntry entry)
    {
        try
        {
            commands.MarkUsed(entry.Id);
            commands.DisplayRun(control.StartCommand(entry, false));
            SetStatus($"正在执行命令 · {entry.Name}");
        }
        catch (ControlError error)
        {
            SetStatus(error.Message);
        }
    }

    private void PreflightMacro()
    {
        var issues = MacroRuntimeManager.Diagnose(macros.Current, lastTarget);
        MessageBox.Show(this, issues.Count == 0
            ? "预检通过。运行时仍会检查目标窗口和输入焦点。"
            : string.Join(Environment.NewLine, issues.Select(issue => "· " + issue)),
            issues.Count == 0 ? "宏预检" : "宏预检发现问题",
            MessageBoxButtons.OK, issues.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    private void ObserveRun(WorkbenchRun run)
    {
        commands.ObserveRun(run);
        if (run.Kind == "command")
            SetStatus($"{(run.ProgramVisible ? "本机接口" : "命令")} · {run.Name} · {CommandPage.StateLabel(run.State)}");
    }

    private void BindProgramTarget()
    {
        if (lastTarget.Window == IntPtr.Zero ||
            WindowsInput.TargetFromWindow(lastTarget.Window).Process != lastTarget.Process)
        {
            SetStatus("请先打开并点选要绑定的窗口。");
            return;
        }
        programTarget = lastTarget;
        commands.SetBoundWindow("宏窗口 · " + WindowsInput.WindowTitle(programTarget.Window));
    }

    private void SetInterface(bool active)
    {
        if (active)
        {
            localServer ??= new LocalControlServer(DispatchFromPipe);
            SetStatus("本机程序接口已启用。");
        }
        else
        {
            localServer?.Dispose();
            localServer = null;
            SetStatus("本机程序接口已关闭。");
        }
    }

    private async Task<object> DispatchFromPipe(Dictionary<string, object?> request, CancellationToken cancellation)
    {
        var response = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var abandon = cancellation.Register(() => response.TrySetCanceled());
        BeginInvoke((Action)(() =>
        {
            if (cancellation.IsCancellationRequested)
                return;
            try
            {
                if (localServer is null)
                    response.TrySetResult(LocalWire.Failure("unavailable", "桌面程序接口已关闭。"));
                else
                    response.TrySetResult(control.Dispatch(request));
            }
            catch (Exception error)
            {
                response.TrySetException(error);
            }
        }));
        return await response.Task.ConfigureAwait(false);
    }

    private WorkbenchRun StartProgramMacro(MacroRecipe macro)
    {
        if (!Enabled)
            throw new ControlError("busy", "桌面工作台正在交互。");
        if (MacroRuntimeManager.NeedsInitialTarget(macro, requireBoundTarget: true))
        {
            var foreground = WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow());
            if (programTarget.Window == IntPtr.Zero || programTarget.Window != foreground.Window ||
                programTarget.Process != foreground.Process)
                throw new ControlError("target_inactive", "请在命令工作台绑定目标窗口，再将该窗口置于前台。");
        }
        if (runtime.Start(programTarget, IntPtr.Zero, Keys.None, macro, pinFocus: false, requireLock: true,
            source: "本机接口") is string error)
            throw new ControlError("macro_start_failed", error);
        var run = runs.Add(macro.Name, "macro", true);
        run.Cancel = () => runtime.StopRun(macro.Id);
        programMacros.Add(macro.Id, run);
        return run;
    }

    private void CompleteProgramMacro(Guid macroId, string state, string message)
    {
        if (programMacros.TryGetValue(macroId, out var run))
        {
            programMacros.Remove(macroId);
            run.Complete(state, message);
        }
    }

    private void Record(string report)
    {
        int limit = Math.Max(1, AppSettings.Current.HistoryLimit);
        while (history.Count >= limit)
            history.Dequeue();
        DateTime now = DateTime.Now;
        history.Enqueue(new RunHistoryEntry
        {
            StartedLocal = now, Report = $"{now:HH:mm:ss} · {report}",
        });
        historyStore.Save(history);
    }

    private void ShowHistory()
    {
        using var dialog = new Form { Text = "本次会话运行记录", ClientSize = new Size(720, 335),
            StartPosition = FormStartPosition.CenterParent, Font = Font, ShowInTaskbar = false };
        dialog.Controls.Add(new TextBox { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true,
            ScrollBars = ScrollBars.Vertical, Text = history.Count == 0 ? "还没有运行记录。" :
                string.Join(Environment.NewLine, history.Reverse().Select(item => item.Report)) });
        dialog.ShowDialog(this);
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        if (macros.Visible && macros.HandleEditorKey(keyData))
            return true;
        if (macros.Visible && keyData == (Keys.Control | Keys.V) && !macros.EditingText)
        {
            macros.PasteClipboard();
            return true;
        }
        return base.ProcessCmdKey(ref message, keyData);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WindowsInput.HotkeyMessage)
        {
            int id = message.WParam.ToInt32();
            if (id == EmergencyId && emergencyRegistered)
            {
                string result = runtime.EmergencyStop();
                triggers?.DiscardPendingInput();
                SetStatus(result);
                return;
            }
            if (quickShortcut?.TryRun(id) == true || (macros.TriggersArmed &&
                (macroShortcut?.TryRun(id) == true || triggers?.Handle(id) == true)))
                return;
        }
        base.WndProc(ref message);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && (!macros.ConfirmDiscard() || !commands.ConfirmDiscard()))
        {
            e.Cancel = true;
            return;
        }
        base.OnFormClosing(e);
        if (!e.Cancel)
            runtime.StopAll();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        UnwatchPower();
        localServer?.Dispose();
        localServer = null;
        runs.Changed -= ObserveRun;
        runs.Dispose();
        runtime.Dispose();
        triggers?.Dispose();
        shortcutWindow.Dispose();
        if (emergencyRegistered)
            WindowsInput.UnregisterHotKey(Handle, EmergencyId);
        quickShortcut.Unregister();
        macroShortcut.Unregister();
        if (foregroundHook != IntPtr.Zero)
            WindowsInput.UnhookWinEvent(foregroundHook);
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            UnwatchPower();
            runtime.Dispose();
        }
        base.Dispose(disposing);
    }

    private void SendQuickText(Keys trigger)
    {
        if (macros.Scratch is MacroRecipe scratch)
            Start(scratch, trigger, previous: false, pinFocus: true, source: "快速粘贴");
        else
            SetStatus("请先在宏工作台粘贴临时文字。");
    }

    private void Start(MacroRecipe macro, Keys trigger, bool previous, bool pinFocus = false, string? source = null)
    {
        var diagnosis = MacroRuntimeManager.Diagnose(macro, lastTarget);
        if (diagnosis.Count != 0)
        {
            SetStatus(diagnosis[0]);
            return;
        }
        if (!Enabled)
            return;

        InputTarget target = previous ? lastTarget : WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow());
        runtime.Start(target, previous ? Handle : IntPtr.Zero, trigger, macro, pinFocus, source: source);
    }

    private void RememberWindow(IntPtr window)
    {
        InputTarget target = WindowsInput.TargetFromWindow(window);
        if (target.Process == 0 || target.Process == WindowsInput.GetCurrentProcessId()
            || WindowsInput.IsDesktopSwitcher(window))
            return;

        lastTarget = target;
        targetLabel.Text = $"上一个窗口 · {WindowsInput.WindowTitle(window)}";
    }

    private const string HookFailure = "低级钩子安装失败，单键/鼠标触发不可用。";
    private string TriggerShortcutWarning => $"有 {triggerShortcutFailures} 个方案快捷键无法注册。";

    private void SetStatus(string message)
    {
        if (triggerShortcutFailures > 0 && message != TriggerShortcutWarning && macros.TriggerConflict == null)
            message = TriggerShortcutWarning + " " + message;
        if (triggers?.HooksFailed == true && message != HookFailure)
            message = HookFailure + " " + message;
        status.Text = runtime.RunningCount <= 1 ? message :
            $"正在运行 {runtime.RunningCount} 个宏 · " + (message.StartsWith("正在运行 ", StringComparison.Ordinal)
                ? "Ctrl+Alt+Q 急停或按住 Esc" : message);
        macros.SetRunning(runtime.RunningMacroIds);
    }

    private sealed class ShortcutBinding
    {
        private readonly MainForm owner;
        private readonly ShortcutPicker picker;
        private readonly string setting;
        private Hotkey configured;
        private bool armed;
        private readonly int firstId;
        private readonly Action<Keys> run;

        internal Hotkey Configured => configured;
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
            configured = Hotkey.Load(setting, fallback);
            picker.SelectShortcut(configured);
            picker.SaveRequested += shortcut => Update(shortcut, save: true);
        }

        internal void SetArmed(bool value)
        {
            if (armed == value)
                return;
            armed = value;
            if (armed)
                Update(configured, save: false);
            else
            {
                Unregister();
                picker.ShowShortcut(null);
            }
        }

        internal bool TryRun(int identifier)
        {
            if (!armed || id == 0 || id != identifier)
                return false;
            run(active.Key);
            return true;
        }

        internal void Unregister()
        {
            if (id != 0)
                WindowsInput.UnregisterHotKey(owner.Handle, id);
            id = 0;
        }

        private void Update(Hotkey shortcut, bool save)
        {
            if (shortcut.Modifiers == 0)
            {
                owner.SetStatus("请至少选择一个修饰键。");
                return;
            }

            if (!armed)
            {
                configured = shortcut;
                if (save)
                    owner.SetStatus(shortcut.TrySave(setting) ? "快捷键已保存，打开触发器总开关后生效。" : "快捷键保存失败。");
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
            configured = shortcut;
            picker.ShowShortcut(active);
            if (save)
                owner.SetStatus(shortcut.TrySave(setting) ? "快捷键已保存。" : "快捷键已生效，保存设置失败。");
        }
    }
}
