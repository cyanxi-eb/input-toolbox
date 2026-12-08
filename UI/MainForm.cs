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
    private readonly Label targetLabel = Theme.Label("目标窗口：尚未找到", 9f);
    private readonly Label status = Theme.Label("就绪", 9f);
    private readonly Icon appIcon;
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
    private bool quickShortcutPaused;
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
        appIcon = Theme.CreateAppIcon();
        Icon = appIcon;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = Theme.UiFont(9.5f);
        ForeColor = Theme.Text;
        BackColor = Theme.Background;
        ClientSize = new Size(1160, 720);
        MinimumSize = new Size(880, 580);

        var brand = Theme.Label("输入工具箱", 13f, bold: true);
        brand.ForeColor = Theme.Accent;
        brand.Margin = new Padding(0, 4, 18, 0);

        Button NavTab(string label)
        {
            var tab = Theme.Button(label);
            tab.MinimumSize = new Size(88, 32);
            tab.Margin = new Padding(0, 0, 6, 0);
            return tab;
        }
        var macroTab = NavTab("宏工作台");
        var commandTab = NavTab("命令工作台");
        var settingsButton = NavTab("设置");
        settingsButton.Name = "settingsNav";
        var dataButton = Theme.Button("数据 ▾", subtle: true);
        var aboutButton = Theme.Button("关于", subtle: true);
        aboutButton.Margin = Padding.Empty;
        var appearanceButton = Theme.Button(AppearanceLabel(), subtle: true);
        appearanceButton.Name = "appearanceButton";
        var appearanceMenu = new ContextMenuStrip();
        foreach (var option in new[] { ThemeMode.Dark, ThemeMode.Light, ThemeMode.System })
        {
            var chosen = option;
            var item = new ToolStripMenuItem(Theme.ModeName(option), null, (_, _) => ChangeAppearance(chosen));
            appearanceMenu.Items.Add(item);
        }
        appearanceMenu.Opening += (_, _) =>
        {
            foreach (ToolStripMenuItem item in appearanceMenu.Items)
                item.Checked = item.Text == Theme.ModeName(Theme.Mode);
        };
        appearanceButton.Click += (_, _) => appearanceMenu.Show(appearanceButton, new Point(0, appearanceButton.Height));
        appearanceButton.Disposed += (_, _) => appearanceMenu.Dispose();
        Action syncAppearance = () => appearanceButton.Text = AppearanceLabel();
        Theme.Changed += syncAppearance;
        appearanceButton.Disposed += (_, _) => Theme.Changed -= syncAppearance;
        var dataMenu = new ContextMenuStrip();
        dataMenu.Items.Add("导入数据…", null, (_, _) => ImportData());
        dataMenu.Items.Add("导出数据…", null, (_, _) => ExportData());
        dataButton.Click += (_, _) => dataMenu.Show(dataButton, new Point(0, dataButton.Height));
        aboutButton.Click += (_, _) => ShowAbout();
        dataButton.Disposed += (_, _) => dataMenu.Dispose();

        var navLeft = Theme.Row(brand, macroTab, commandTab, settingsButton);
        navLeft.Dock = DockStyle.Left;
        var navRight = Theme.Row(appearanceButton, dataButton, aboutButton);
        navRight.Dock = DockStyle.Right;
        var headerBar = new Panel
        {
            Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = new Padding(18, 10, 18, 10),
            Margin = Padding.Empty,
        };
        headerBar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, headerBar.Height - 1, headerBar.Width, headerBar.Height - 1);
        };
        headerBar.Controls.Add(navRight);
        headerBar.Controls.Add(navLeft);

        var storedHistory = historyStore.Load();
        foreach (var item in storedHistory)
            history.Enqueue(item);
        var workspace = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(14, 12, 14, 10) };
        var settingsPage = new SettingsPage(ApplySettings, SetStatus) { Visible = false };
        workspace.Controls.AddRange([macros, commands, settingsPage]);

        void StyleTab(Button tab, bool active)
        {
            tab.BackColor = active ? Theme.AccentLight : Theme.Surface;
            tab.ForeColor = active ? Theme.Accent : Theme.Muted;
            tab.Font = Theme.UiFont(9.5f, bold: active);
            tab.FlatAppearance.BorderColor = active ? Theme.AccentBorder : Theme.Surface;
        }
        void ShowPage(string page)
        {
            macros.Visible = page == "macro";
            commands.Visible = page == "command";
            settingsPage.Visible = page == "settings";
            if (settingsPage.Visible)
            {
                settingsPage.SetAbout(dataDirectory, quickShortcut?.Configured.ToString() ?? Hotkey.Default.ToString());
                settingsPage.RefreshRecent();
                settingsPage.BringToFront();
            }
            StyleTab(macroTab, page == "macro");
            StyleTab(commandTab, page == "command");
            StyleTab(settingsButton, page == "settings");
        }
        ShowPage("macro");
        macroTab.Click += (_, _) => ShowPage("macro");
        commandTab.Click += (_, _) => ShowPage("command");
        settingsButton.Click += (_, _) => ShowPage("settings");

        targetLabel.AutoSize = status.AutoSize = false;
        targetLabel.Dock = status.Dock = DockStyle.Fill;
        targetLabel.AutoEllipsis = status.AutoEllipsis = true;
        targetLabel.UseMnemonic = status.UseMnemonic = false;
        targetLabel.TextAlign = status.TextAlign = ContentAlignment.MiddleLeft;
        targetLabel.Margin = status.Margin = new Padding(0, 0, 12, 0);
        targetLabel.ForeColor = Theme.Muted;
        status.ForeColor = Theme.Accent;
        var emergencyBadge = Theme.Label("急停 Ctrl+Alt+Q", 8.5f);
        emergencyBadge.AutoSize = false;
        emergencyBadge.Dock = DockStyle.Fill;
        emergencyBadge.TextAlign = ContentAlignment.MiddleRight;
        emergencyBadge.ForeColor = Theme.Muted;
        emergencyBadge.Margin = Padding.Empty;

        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Theme.Surface,
            Padding = new Padding(18, 0, 18, 0),
            ColumnCount = 3, RowCount = 1,
        };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 16));
        footer.Controls.Add(targetLabel, 0, 0);
        footer.Controls.Add(status, 1, 0);
        footer.Controls.Add(emergencyBadge, 2, 0);

        var shell = Theme.Stack(Padding.Empty,
            (headerBar, SizeType.Absolute, 54),
            (workspace, SizeType.Percent, 100),
            (footer, SizeType.Absolute, 32));
        Controls.Add(shell);
        // Size the header and footer from their real content so nothing is clipped at higher DPI or with symbol fonts.
        void FitChrome()
        {
            int content = Math.Max(navLeft.GetPreferredSize(Size.Empty).Height, navRight.GetPreferredSize(Size.Empty).Height);
            int header = Math.Max(54 * DeviceDpi / 96, content + headerBar.Padding.Vertical + 2);
            if ((int)shell.RowStyles[0].Height != header)
                shell.RowStyles[0].Height = header;
            int footerHeight = Math.Max(32 * DeviceDpi / 96, TextRenderer.MeasureText("急停", status.Font).Height + 14);
            if ((int)shell.RowStyles[2].Height != footerHeight)
                shell.RowStyles[2].Height = footerHeight;
        }
        Load += (_, _) => FitChrome();
        DpiChanged += (_, _) => BeginInvoke((Action)FitChrome);
        navRight.SizeChanged += (_, _) => FitChrome();
        navLeft.SizeChanged += (_, _) => FitChrome();

        var quickPicker = new ShortcutPicker();
        var macroPicker = new ShortcutPicker();
        shortcutWindow = CreateShortcutWindow(quickPicker, macroPicker);
        quickShortcut = new ShortcutBinding(quickPicker, "Hotkey", "临时文字快捷键", Hotkey.Default);
        macroShortcut = new ShortcutBinding(macroPicker, "MacroHotkey", "当前宏快捷键", Hotkey.MacroDefault);
        quickPicker.SaveRequested = binding => SaveShortcut(quickShortcut, macroShortcut, binding);
        macroPicker.SaveRequested = binding => SaveShortcut(macroShortcut, quickShortcut, binding);
        macros.PlayRequested += () => Start(macros.Current, Keys.None, previous: true);
        macros.StopRequested += () =>
        {
            runtime.StopAll();
            triggers?.DiscardPendingInput();
        };
        macros.StopCurrentRequested += id => runtime.StopRun(id);
        macros.StatusChanged += SetStatus;
        macros.ShortcutSettingsRequested += () =>
        {
            quickPicker.ShowBinding(quickShortcut.Configured);
            macroPicker.ShowBinding(macroShortcut.Configured);
            shortcutWindow.ShowDialog(this);
        };
        macros.WorkspaceChanged += () =>
        {
            if (macros.TriggersArmed)
                quickShortcutPaused = false;
            ConfigureTriggers();
        };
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

        Theme.ApplyTo(this);
        foregroundHandler = (_, _, window, _, _, _, _) =>
        {
            RememberWindow(window);
            triggers?.RefreshG502Scope();
        };
        if (watchDesktop)
        {
            RememberWindow(WindowsInput.GetForegroundWindow());
            Shown += (_, _) =>
            {
                foregroundHook = WindowsInput.WatchForeground(foregroundHandler);
                triggers = new MacroTriggers(Handle, () => Enabled, RunTrigger, Record,
                    runtime.FindRunId, (macroId, runId) => runtime.StopRun(macroId, runId),
                    emergency: () => BeginInvoke((Action)EmergencyStop));
                triggers.DeviceWarning += SetStatus;
                emergencyRegistered = WindowsInput.RegisterShortcut(Handle, EmergencyId, new Hotkey(Modifiers.Ctrl | Modifiers.Alt, Keys.Q));
                if (AppSettings.Current.AutoArmTriggers)
                    macros.SetTriggersArmed(true);
                ConfigureTriggers();
                if (macros.SavedSchemes.Select(scheme => MacroTrigger.ValidateTriggers(scheme.Macros, scheme.GShiftTrigger))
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
        Theme.SetMode(AppSettings.Current.Appearance);
        runtime.ConfigureSettings();
        bool needsTrim = history.Count > AppSettings.Current.HistoryLimit;
        while (history.Count > AppSettings.Current.HistoryLimit)
            history.Dequeue();
        SetStatus(needsTrim && !historyStore.Save(history)
            ? "设置已保存，运行历史暂未能写入磁盘。"
            : "设置已保存。");
    }

    private static string AppearanceLabel() => Theme.Mode switch
    {
        ThemeMode.Light => "☀ 亮色 ▾",
        ThemeMode.System => "◐ 跟随系统 ▾",
        _ => "☾ 暗色 ▾",
    };

    internal void ChangeAppearance(ThemeMode value)
    {
        var updated = AppSettings.Current.Clone();
        updated.Appearance = value;
        bool saved = AppSettings.TryApply(updated);
        Theme.SetMode(value);
        SetStatus(saved ? $"外观已切换为「{Theme.ModeName(value)}」。" : "外观已切换，但设置未能写入磁盘。");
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
            SetStatus(macros.SavedSchemes.Select(scheme => MacroTrigger.ValidateTriggers(scheme.Macros, scheme.GShiftTrigger))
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
        var window = new Form
        {
            Text = "全局快捷键", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(580, 365), FormBorderStyle = FormBorderStyle.FixedDialog, Font = Font,
            BackColor = Theme.Background, ShowInTaskbar = false, MinimizeBox = false, MaximizeBox = false,
        };
        var close = Theme.Button("关闭");
        close.DialogResult = DialogResult.Cancel;
        window.CancelButton = close;
        var note = Theme.Label("全局急停固定为 Ctrl+Alt+Q（运行时也可按住 Esc 停止）", 9f);
        note.ForeColor = Theme.Muted;
        var bottom = Theme.Row(close);
        bottom.FlowDirection = FlowDirection.RightToLeft;
        window.Controls.Add(Theme.Stack(new Padding(18),
            (Theme.Label("临时文字快速粘贴", 10.5f, true), SizeType.AutoSize, 0),
            (quick, SizeType.Absolute, ShortcutPicker.CardHeight),
            (Theme.Label("运行当前编辑宏", 10.5f, true), SizeType.AutoSize, 0),
            (macro, SizeType.Absolute, ShortcutPicker.CardHeight),
            (note, SizeType.AutoSize, 0),
            (bottom, SizeType.AutoSize, 0)));
        return window;
    }

    private void ConfigureTriggers()
    {
        if (triggers is null)
            return;
        bool armed = macros.TriggersArmed;
        var recipes = new List<MacroRecipe>();
        if (!quickShortcutPaused)
            recipes.Add(quickShortcut.Recipe);
        if (armed)
        {
            recipes.Add(macroShortcut.Recipe);
            recipes.AddRange(macros.ArmedRecipes);
        }
        var gShift = armed ? macros.ActiveGShiftTrigger : null;
        triggerShortcutFailures = triggers.Configure(recipes, recipes.Count > 0 || gShift is not null, gShift);
        if (MacroTrigger.ValidateTriggers(recipes, gShift) is string warning)
            SetStatus(warning);
        else if (triggerShortcutFailures > 0)
            SetStatus(TriggerShortcutWarning);
        else if (triggers.HooksFailed)
            SetStatus(HookFailure);
        else if (!armed)
            SetStatus("触发器总开关已关闭。");
    }

    private string SaveShortcut(ShortcutBinding slot, ShortcutBinding other, TriggerBinding binding)
    {
        if (!binding.IsValid || binding.IsEmergency)
            return "请录入可用的快捷键。";
        if (binding.Matches(other.Configured))
            return $"这个键已用于{other.Recipe.Name}。";
        if (macros.ArmedRecipes.FirstOrDefault(recipe => recipe.Trigger is { UsesBinding: true } trigger &&
            binding.Matches(TriggerBinding.From(trigger))) is { } conflict)
            return $"这个键已绑定「{conflict.Name}」。";

        var previous = slot.Configured;
        bool pausedBefore = quickShortcutPaused;
        slot.Configured = binding;
        if (slot == quickShortcut)
            quickShortcutPaused = false;
        ConfigureTriggers();
        if ((slot == quickShortcut || macros.TriggersArmed) && triggers is { } router && !router.HasBinding(slot.Recipe.Id))
        {
            slot.Configured = previous;
            quickShortcutPaused = pausedBefore;
            ConfigureTriggers();
            slot.Picker.ShowBinding(previous);
            return "无法启用此键，原配置已恢复。";
        }
        if (!binding.Save(slot.Setting))
        {
            slot.Configured = previous;
            quickShortcutPaused = pausedBefore;
            ConfigureTriggers();
            slot.Picker.ShowBinding(previous);
            return "保存失败，原配置已恢复。";
        }
        return slot == macroShortcut && !macros.TriggersArmed ? "已保存，启用触发器后生效。" : "已保存。";
    }

    private void RunTrigger(MacroRecipe recipe, Keys key)
    {
        if (recipe.Id == quickShortcut.Recipe.Id)
        {
            SendQuickText(key);
            return;
        }
        if (recipe.Id == macroShortcut.Recipe.Id)
        {
            var current = macros.Current;
            if (current.Enabled)
                Start(current, key, previous: false);
            return;
        }
        Start(recipe, key, previous: false, source: recipe.Trigger?.Kind switch
        {
            TriggerKind.Key => "单键触发",
            TriggerKind.MouseButton => "鼠标触发",
            TriggerKind.Interval => "定间隔触发",
            TriggerKind.Daily => "每日触发",
            TriggerKind.Foreground => "前台应用触发",
            _ => "方案快捷键",
        });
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
        using var dialog = new Form
        {
            Text = "运行记录", ClientSize = new Size(760, 400), MinimumSize = new Size(520, 280),
            StartPosition = FormStartPosition.CenterParent, Font = Font, BackColor = Theme.Surface, ShowInTaskbar = false,
        };
        var box = new TextBox
        {
            Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, BackColor = Theme.SurfaceSubtle,
            Font = Theme.MonoFont(9.5f), ScrollBars = ScrollBars.Vertical,
            Text = history.Count == 0 ? "还没有运行记录。" :
                string.Join(Environment.NewLine, history.Reverse().Select(item => item.Report)),
        };
        var copy = Theme.Button("复制全部");
        var clear = Theme.Button("清空记录", danger: true);
        var close = Theme.Button("关闭");
        close.DialogResult = DialogResult.Cancel;
        dialog.CancelButton = close;
        copy.Enabled = clear.Enabled = history.Count > 0;
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(box.Text); }
            catch (System.Runtime.InteropServices.ExternalException) { }
        };
        clear.Click += (_, _) =>
        {
            history.Clear();
            historyStore.Save(history);
            box.Text = "还没有运行记录。";
            copy.Enabled = clear.Enabled = false;
        };
        var footerRow = Theme.Row(copy, clear, close);
        footerRow.Margin = new Padding(0, 8, 0, 0);
        dialog.Controls.Add(Theme.Stack(new Padding(14),
            (box, SizeType.Percent, 100),
            (footerRow, SizeType.AutoSize, 0)));
        dialog.ShowDialog(this);
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        if (macros.Visible && macros.HandleEditorKey(keyData))
            return true;
        if (commands.Visible && commands.HandleEditorKey(keyData))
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
                EmergencyStop();
                return;
            }
            if (triggers?.Handle(id) == true)
                return;
        }
        base.WndProc(ref message);
    }

    private void EmergencyStop()
    {
        string result = runtime.EmergencyStop();
        quickShortcutPaused = true;
        if (macros.TriggersArmed)
            macros.SetTriggersArmed(false);
        else
            ConfigureTriggers();
        SetStatus(result + " 触发器已停用。");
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
        if (emergencyRegistered)
            WindowsInput.UnregisterHotKey(Handle, EmergencyId);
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
            shortcutWindow?.Dispose();
            appIcon?.Dispose();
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
        targetLabel.Text = $"目标窗口：{WindowsInput.WindowTitle(window)}";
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
        internal ShortcutPicker Picker { get; }
        internal string Setting { get; }
        internal MacroRecipe Recipe { get; }
        internal TriggerBinding Configured
        {
            get => TriggerBinding.From(Recipe.Trigger!);
            set => Recipe.Trigger = value.ToTrigger();
        }

        internal ShortcutBinding(ShortcutPicker picker, string setting, string name, Hotkey fallback)
        {
            Picker = picker;
            Setting = setting;
            Recipe = new MacroRecipe { Name = name };
            Configured = TriggerBinding.Load(setting, fallback);
            Picker.ShowBinding(Configured);
        }
    }
}
