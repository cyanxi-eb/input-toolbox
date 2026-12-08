using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class MacroTriggers : IDisposable
{
    private readonly IntPtr owner;
    private readonly Func<bool> canRun;
    private readonly Action<MacroRecipe, Keys> run;
    private readonly Action<string> record;
    private readonly Func<Guid, Guid?> currentRun;
    private readonly Func<Guid, Guid, bool> stopRun;
    private readonly Func<string?> foregroundImage;
    private readonly bool installHooks;
    private readonly TriggerHooks hooks;
    private readonly Timer timer = new() { Interval = 250 };
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Dictionary<int, MacroRecipe> shortcuts = new();
    private readonly List<Entry> others = [];
    private readonly object gate = new();
    private sealed class Bindings
    {
        internal readonly Dictionary<(Keys Key, bool GShift), MacroRecipe> Keys = new();
        internal readonly Dictionary<(TriggerButton Button, bool GShift), MacroRecipe> Buttons = new();
        internal readonly Dictionary<(Modifiers, Keys), MacroRecipe> Shortcuts = new();
        internal MacroTrigger? GShiftTrigger;
        internal TriggerBinding? GShiftBinding;
    }
    private volatile Bindings bindings = new();
    private readonly Dictionary<Keys, MacroRecipe> downKeys = new();
    private readonly Dictionary<TriggerButton, MacroRecipe> downButtons = new();
    private readonly Dictionary<Guid, Guid> heldRuns = new();
    private G502ButtonSession? g502;
    private string? g502Error;
    private long lastDeviceScopeCheck;
    private volatile bool armed;
    private volatile bool gShiftActive;
    internal bool HooksFailed { get; private set; }
    internal bool IsGShiftActive => gShiftActive;
    internal event Action<string>? DeviceWarning;
    internal event Action<bool>? GShiftChanged;

    internal MacroTriggers(IntPtr owner, Func<bool> canRun, Action<MacroRecipe, Keys> run, Action<string> record,
        Func<Guid, Guid?>? currentRun = null, Func<Guid, Guid, bool>? stopRun = null,
        bool installHooks = true, Func<string?>? foregroundImage = null, Action? emergency = null)
    {
        this.owner = owner;
        this.canRun = canRun;
        this.run = run;
        this.record = record;
        this.currentRun = currentRun ?? (_ => null);
        this.stopRun = stopRun ?? ((_, _) => false);
        this.installHooks = installHooks;
        this.foregroundImage = foregroundImage ?? (() => ImageName(
            WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow()).Process));
        hooks = new TriggerHooks(() => armed, HandleInput, IsBound, CanIntercept, emergency);
        timer.Tick += (_, _) =>
        {
            lock (gate)
            {
                hooks.Drain();
                if (g502 is { } device)
                {
                    long now = clock.ElapsedMilliseconds;
                    if (now - lastDeviceScopeCheck >= 45)
                    {
                        lastDeviceScopeCheck = now;
                        RefreshG502Scope();
                    }
                    device.Drain(HandleInputCore);
                    string? failure = device.Error;
                    if (failure is not null && failure != g502Error)
                    {
                        record(failure);
                        DeviceWarning?.Invoke(failure);
                    }
                    g502Error = failure;
                }
                if (others.Count > 0 && clock.ElapsedMilliseconds - lastPulse >= 250)
                    Check();
            }
        };
    }

    private InputTarget seen;
    private long lastPulse;
    private DateTime lastWall;
    private int nextId = 100;

    internal bool IsBound(TriggerHooks.TriggerEvent input)
    {
        return IsGShiftInput(input) || FindBinding(input) is not null;
    }

    private bool IsGShiftInput(TriggerHooks.TriggerEvent input)
    {
        if (bindings.GShiftBinding is not TriggerBinding shift)
            return false;
        return input.Kind switch
        {
            TriggerKind.Key => shift.Kind == TriggerKind.Key && shift.Key == MacroKeys.Normalize(input.Key),
            TriggerKind.MouseButton => shift.Kind == TriggerKind.MouseButton && shift.Button == input.Button,
            _ => false,
        };
    }

    private MacroRecipe? FindBinding(TriggerHooks.TriggerEvent input)
    {
        var snapshot = bindings;
        bool shift = gShiftActive;
        return input.Kind switch
        {
            TriggerKind.Key when snapshot.Keys.TryGetValue((MacroKeys.Normalize(input.Key), shift), out var key) => key,
            TriggerKind.MouseButton when snapshot.Buttons.TryGetValue((input.Button, shift), out var mouse) => mouse,
            TriggerKind.Shortcut when snapshot.Shortcuts.TryGetValue((input.Modifiers, input.Key), out var combo) => combo,
            _ => null,
        };
    }

    private bool CanIntercept(TriggerHooks.TriggerEvent input, Point? point)
    {
        if (!canRun())
            return false;
        uint toolbox = WindowsInput.GetCurrentProcessId();
        var foreground = WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow());
        if (foreground.Process == toolbox || (point is { } position && WindowsInput.TargetFromPoint(position).Process == toolbox))
            return false;
        if (IsGShiftInput(input))
            return true;
        if (FindBinding(input)?.Trigger is not { } trigger)
            return false;
        return MatchesTarget(trigger);
    }

    private bool MatchesTarget(MacroTrigger trigger) => string.IsNullOrEmpty(trigger.TargetExe) ||
        string.Equals(trigger.TargetExe, foregroundImage(), StringComparison.OrdinalIgnoreCase);

    internal void RefreshG502Scope()
    {
        if (g502 is not { } device)
            return;
        int mask = 0;
        if (armed && canRun() && WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow()).Process != WindowsInput.GetCurrentProcessId())
        {
            var snapshot = bindings;
            if (snapshot.GShiftTrigger is { Kind: TriggerKind.MouseButton } shift && TriggerInput.IsG502(shift.Button))
                mask |= 1 << TriggerInput.G502Slot(shift.Button);
            foreach (var item in snapshot.Buttons)
                if (TriggerInput.IsG502(item.Key.Button) && MatchesTarget(item.Value.Trigger!))
                    mask |= 1 << TriggerInput.G502Slot(item.Key.Button);
        }
        device.Mask = mask;
    }

    internal int Configure(IEnumerable<MacroRecipe> recipes, bool enabled, MacroTrigger? gShiftTrigger = null)
    {
        lock (gate)
            return ConfigureCore(recipes, enabled, gShiftTrigger);
    }

    internal bool HasBinding(Guid recipeId) => shortcuts.Values.Any(recipe => recipe.Id == recipeId) ||
        (!HooksFailed && bindings.Keys.Values.Any(recipe => recipe.Id == recipeId)) ||
        bindings.Buttons.Any(entry => entry.Value.Id == recipeId && (!HooksFailed || TriggerInput.IsG502(entry.Key.Button)));

    private int ConfigureCore(IEnumerable<MacroRecipe> recipes, bool enabled, MacroTrigger? gShiftTrigger)
    {
        Reset();
        if (!enabled)
            return 0;

        var snapshot = new Bindings();
        if (gShiftTrigger is not null && gShiftTrigger.IsValidGShiftKey())
        {
            snapshot.GShiftTrigger = gShiftTrigger;
            snapshot.GShiftBinding = TriggerBinding.From(gShiftTrigger);
        }

        int failures = 0;
        lastPulse = clock.ElapsedMilliseconds;
        lastWall = DateTime.Now;
        seen = WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow());
        foreach (var recipe in recipes)
        {
            if (!recipe.Enabled || recipe.Trigger is not { } trigger || trigger.Kind == TriggerKind.Manual)
                continue;
            if (trigger.Kind == TriggerKind.Shortcut)
            {
                int id = nextId++;
                if (nextId >= 0xBFFF)
                    nextId = 100;
                var combo = (trigger.Modifiers, trigger.Key);
                if (!snapshot.Shortcuts.ContainsKey(combo) && WindowsInput.RegisterShortcut(owner, id, new Hotkey(trigger.Modifiers, trigger.Key)))
                {
                    shortcuts.Add(id, recipe);
                    snapshot.Shortcuts.Add(combo, recipe);
                }
                else
                    failures++;
            }
            else if (trigger.Kind == TriggerKind.Key)
            {
                if (snapshot.GShiftBinding is TriggerBinding shift && shift.Matches(TriggerBinding.From(trigger)))
                {
                    record($"「{recipe.Name}」的触发键与 G-Shift 切换键冲突，已跳过。");
                    continue;
                }
                string layer = trigger.GShift ? "G-Shift 层键 " : "键 ";
                AddBinding(snapshot.Keys, (MacroKeys.Normalize(trigger.Key), trigger.GShift), recipe, $"{layer}{Hotkey.KeyName(trigger.Key)}");
            }
            else if (trigger.Kind == TriggerKind.MouseButton)
            {
                if (snapshot.GShiftBinding is TriggerBinding shift && shift.Matches(TriggerBinding.From(trigger)))
                {
                    record($"「{recipe.Name}」的触发键与 G-Shift 切换键冲突，已跳过。");
                    continue;
                }
                string layer = trigger.GShift ? "G-Shift 层 " : "";
                AddBinding(snapshot.Buttons, (trigger.Button, trigger.GShift), recipe, $"{layer}{TriggerInput.NameOf(trigger.Button)}");
            }
            else
            {
                others.Add(new Entry(recipe, trigger, lastPulse + trigger.Seconds * 1000L));
            }
        }
        bindings = snapshot;
        armed = true;
        bool hasG502 = snapshot.GShiftTrigger is { Kind: TriggerKind.MouseButton } gs && TriggerInput.IsG502(gs.Button);
        bool hasStandard = snapshot.Keys.Count != 0 ||
            (snapshot.GShiftTrigger is { Kind: TriggerKind.Key }) ||
            (snapshot.GShiftTrigger is { Kind: TriggerKind.MouseButton } gsMouse && !TriggerInput.IsG502(gsMouse.Button));
        foreach (var entry in snapshot.Buttons.Keys)
            if (TriggerInput.IsG502(entry.Button))
                hasG502 = true;
            else
                hasStandard = true;
        bool hasRaw = hasStandard || hasG502;
        if (hasRaw && installHooks)
            HooksFailed = !hooks.Install();
        if (hasG502 && installHooks)
        {
            g502 = new G502ButtonSession();
            RefreshG502Scope();
        }
        bool pollInputs = hasG502 || (hasStandard && !HooksFailed);
        timer.Interval = pollInputs ? 15 : 250;
        if (others.Count > 0 || pollInputs)
            timer.Start();
        return failures;
    }

    internal bool Handle(int id)
    {
        if (!shortcuts.TryGetValue(id, out var macro))
            return false;
        if (canRun())
            run(macro, macro.Trigger!.Key);
        else
            record($"{macro.Name} · 系统忙，已跳过快捷键触发。");
        return true;
    }

    private void AddBinding<T>(Dictionary<T, MacroRecipe> index, T key, MacroRecipe recipe, string label)
        where T : struct
    {
        if (index.TryGetValue(key, out var first))
            record($"「{first.Name}」和「{recipe.Name}」绑定了同一个{label}，仅启用前者。");
        else
            index.Add(key, recipe);
    }

    internal void HandleInput(TriggerHooks.TriggerEvent input, bool releasedInBatch = false)
    {
        lock (gate)
            HandleInputCore(input, releasedInBatch);
    }

    private void HandleInputCore(TriggerHooks.TriggerEvent input, bool releasedInBatch)
    {
        bool device = input.Kind == TriggerKind.MouseButton && TriggerInput.IsG502(input.Button);
        if (!armed || (HooksFailed && !device))
            return;

        if (IsGShiftInput(input))
        {
            if (input.Down)
            {
                if (input.Modified)
                    return;
                if (device && installHooks && WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow()).Process == WindowsInput.GetCurrentProcessId())
                    return;
                if (!gShiftActive)
                {
                    gShiftActive = true;
                    GShiftChanged?.Invoke(true);
                }
            }
            else if (gShiftActive)
            {
                gShiftActive = false;
                GShiftChanged?.Invoke(false);
            }
            return;
        }

        if (input.Kind == TriggerKind.Shortcut)
        {
            if (FindBinding(input) is { } shortcutMacro && canRun() && input.Down)
                run(shortcutMacro, input.Key);
            return;
        }

        if (!input.Down)
        {
            MacroRecipe? releasedMacro = null;
            if (input.Kind == TriggerKind.Key)
            {
                var key = MacroKeys.Normalize(input.Key);
                if (!downKeys.TryGetValue(key, out releasedMacro))
                    return;
                downKeys.Remove(key);
            }
            else if (input.Kind == TriggerKind.MouseButton)
            {
                if (!downButtons.TryGetValue(input.Button, out releasedMacro))
                    return;
                downButtons.Remove(input.Button);
            }
            // Release the captured run even if G-Shift or window focus changed since the original press.
            if (releasedMacro is not null && heldRuns.TryGetValue(releasedMacro.Id, out Guid held))
            {
                heldRuns.Remove(releasedMacro.Id);
                stopRun(releasedMacro.Id, held);
            }
            return;
        }

        if (FindBinding(input) is not { } macro)
            return;

        if (!input.IsPulse)
        {
            if (input.Kind == TriggerKind.Key)
            {
                var key = MacroKeys.Normalize(input.Key);
                if (downKeys.ContainsKey(key))
                    return;
                downKeys[key] = macro;
            }
            else
            {
                if (downButtons.ContainsKey(input.Button))
                    return;
                downButtons[input.Button] = macro;
            }
        }

        if (input.Modified)
            return;

        var trigger = macro.Trigger!;
        if (releasedInBatch && trigger.Mode == TriggerMode.Hold)
            return;
        if (!MatchesTarget(trigger))
            return;
        if (device && installHooks && WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow()).Process == WindowsInput.GetCurrentProcessId())
            return;
        if (!canRun())
        {
            record($"{macro.Name} · 系统忙，已跳过触发。");
            return;
        }
        if (currentRun(macro.Id) is Guid active)
        {
            if (trigger.Mode == TriggerMode.Toggle)
                stopRun(macro.Id, active);
            else
                record($"{macro.Name} · 已在运行，已跳过触发。");
            return;
        }
        // A raw hold must start while the physical trigger is still down.
        run(macro, Keys.None);
        if (trigger.Mode == TriggerMode.Hold && currentRun(macro.Id) is Guid started)
            heldRuns[macro.Id] = started;
    }

    private void Check()
    {
        long now = clock.ElapsedMilliseconds;
        DateTime wall = DateTime.Now;
        var target = WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow());
        bool newWindow = target.Process != seen.Process;
        seen = target;
        bool gap = now - lastPulse > 2000;
        bool minuteChanged = wall > lastWall && (wall - lastWall).TotalSeconds < 3 &&
            (wall.Date != lastWall.Date || wall.Hour != lastWall.Hour || wall.Minute != lastWall.Minute);
        lastPulse = now;
        lastWall = wall;
        string? image = null;
        bool inspected = false;
        foreach (var entry in others)
        {
            var trigger = entry.Trigger;
            bool due = trigger.Kind switch
            {
                TriggerKind.Interval => now >= entry.Next,
                TriggerKind.Daily => minuteChanged && entry.LastDaily != wall.Date &&
                    trigger.MinuteOfDay == wall.Hour * 60 + wall.Minute,
                TriggerKind.Foreground => newWindow,
                _ => false,
            };
            if (!due)
                continue;
            if (trigger.Kind == TriggerKind.Interval)
                entry.Next += (1 + (now - entry.Next) / (trigger.Seconds * 1000L)) * trigger.Seconds * 1000L;
            if (trigger.Kind == TriggerKind.Daily)
                entry.LastDaily = wall.Date;
            if (gap)
            {
                if (trigger.Kind != TriggerKind.Foreground)
                    record($"{entry.Recipe.Name} · 系统暂停期间的触发已跳过。");
                continue;
            }
            if (!inspected)
            {
                image = ImageName(target.Process);
                inspected = true;
            }
            if (image is not null && string.Equals(image, trigger.TargetExe, StringComparison.OrdinalIgnoreCase))
            {
                if (canRun())
                    run(entry.Recipe, Keys.None);
                else
                    record($"{entry.Recipe.Name} · 系统忙，已跳过触发。");
            }
            else if (trigger.Kind == TriggerKind.Daily)
            {
                record($"{entry.Recipe.Name} · 目标应用未在前台，已跳过每日触发。");
            }
        }
    }

    private static string? ImageName(uint id)
    {
        try
        {
            using var process = Process.GetProcessById((int)id);
            return process.ProcessName + ".exe";
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    internal void DiscardPendingInput()
    {
        hooks.Clear();
        heldRuns.Clear();
        downKeys.Clear();
        downButtons.Clear();
        if (gShiftActive)
        {
            gShiftActive = false;
            GShiftChanged?.Invoke(false);
        }
    }

    private void Reset()
    {
        armed = false;
        if (gShiftActive)
        {
            gShiftActive = false;
            GShiftChanged?.Invoke(false);
        }
        timer.Stop();
        hooks.Clear();
        HooksFailed = false;
        foreach (var held in heldRuns)
            stopRun(held.Key, held.Value);
        heldRuns.Clear();
        g502?.Dispose();
        g502 = null;
        g502Error = null;
        bindings = new Bindings();
        downKeys.Clear();
        downButtons.Clear();
        foreach (int id in shortcuts.Keys)
            WindowsInput.UnregisterHotKey(owner, id);
        shortcuts.Clear();
        others.Clear();
    }

    public void Dispose()
    {
        Reset();
        hooks.Dispose();
        timer.Dispose();
    }

    private sealed class Entry(MacroRecipe recipe, MacroTrigger trigger, long next)
    {
        internal readonly MacroRecipe Recipe = recipe;
        internal readonly MacroTrigger Trigger = trigger;
        internal long Next = next;
        internal DateTime LastDaily;
    }
}
