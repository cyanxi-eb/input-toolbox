using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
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
        internal readonly Dictionary<Keys, MacroRecipe> Keys = new();
        internal readonly Dictionary<ClickButton, MacroRecipe> Buttons = new();
    }
    private volatile Bindings bindings = new();
    private readonly HashSet<Keys> downKeys = [];
    private readonly HashSet<ClickButton> downButtons = [];
    private readonly Dictionary<Guid, Guid> heldRuns = new();
    private volatile bool armed;
    internal bool HooksFailed { get; private set; }

    internal MacroTriggers(IntPtr owner, Func<bool> canRun, Action<MacroRecipe, Keys> run, Action<string> record,
        Func<Guid, Guid?>? currentRun = null, Func<Guid, Guid, bool>? stopRun = null,
        bool installHooks = true, Func<string?>? foregroundImage = null)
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
        hooks = new TriggerHooks(() => armed, HandleInput, IsBound);
        timer.Tick += (_, _) =>
        {
            lock (gate)
            {
                hooks.Drain();
                if (others.Count > 0)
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
        var snapshot = bindings;
        return input.Kind == TriggerKind.Key ? snapshot.Keys.ContainsKey(input.Key) : snapshot.Buttons.ContainsKey(input.Button);
    }

    internal int Configure(IEnumerable<MacroRecipe> recipes, bool enabled)
    {
        lock (gate)
            return ConfigureCore(recipes, enabled);
    }

    private int ConfigureCore(IEnumerable<MacroRecipe> recipes, bool enabled)
    {
        Reset();
        if (!enabled)
            return 0;

        var snapshot = new Bindings();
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
                if (WindowsInput.RegisterShortcut(owner, id, new Hotkey(trigger.Modifiers, trigger.Key)))
                    shortcuts.Add(id, recipe);
                else
                    failures++;
            }
            else if (trigger.Kind == TriggerKind.Key)
            {
                AddBinding(snapshot.Keys, trigger.Key, recipe, $"键 {Hotkey.KeyName(trigger.Key)}");
            }
            else if (trigger.Kind == TriggerKind.MouseButton)
            {
                AddBinding(snapshot.Buttons, trigger.Button, recipe, $"鼠标键 {MacroStep.ButtonName(trigger.Button)}");
            }
            else
            {
                others.Add(new Entry(recipe, trigger, lastPulse + trigger.Seconds * 1000L));
            }
        }
        bindings = snapshot;
        armed = true;
        bool hasRaw = snapshot.Keys.Count != 0 || snapshot.Buttons.Count != 0;
        if (hasRaw && installHooks)
        {
            HooksFailed = !hooks.Install();
            CaptureHeldInputs();
        }
        if (others.Count > 0 || (hasRaw && !HooksFailed))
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
        if (!armed || HooksFailed)
            return;
        var snapshot = bindings;
        MacroRecipe? macro;
        if (input.Kind == TriggerKind.Key && snapshot.Keys.TryGetValue(input.Key, out macro))
        {
            if (!(input.Down ? downKeys.Add(input.Key) : downKeys.Remove(input.Key)))
                return;
        }
        else if (input.Kind == TriggerKind.MouseButton && snapshot.Buttons.TryGetValue(input.Button, out macro))
        {
            if (!(input.Down ? downButtons.Add(input.Button) : downButtons.Remove(input.Button)))
                return;
        }
        else
            return;

        if (!input.Down)
        {
            // Release the captured run even if focus has moved since the original press.
            if (heldRuns.TryGetValue(macro.Id, out Guid held))
            {
                heldRuns.Remove(macro.Id);
                stopRun(macro.Id, held);
            }
            return;
        }
        if (input.Modified)
            return;

        var trigger = macro.Trigger!;
        if (releasedInBatch && trigger.Mode == TriggerMode.Hold)
            return;
        if (!string.IsNullOrEmpty(trigger.TargetExe) &&
            !string.Equals(trigger.TargetExe, foregroundImage(), StringComparison.OrdinalIgnoreCase))
            return;
        if (currentRun(macro.Id) is Guid active)
        {
            if (trigger.Mode == TriggerMode.Toggle)
                stopRun(macro.Id, active);
            else
                record($"{macro.Name} · 已在运行，已跳过触发。");
            return;
        }
        if (!canRun())
        {
            record($"{macro.Name} · 系统忙，已跳过触发。");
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
        CaptureHeldInputs();
    }

    private void CaptureHeldInputs()
    {
        downKeys.Clear();
        downButtons.Clear();
        foreach (var key in bindings.Keys.Keys)
            if (WindowsInput.IsDown(key))
                downKeys.Add(key);
        foreach (var button in bindings.Buttons.Keys)
            if (WindowsInput.IsDown(button switch { ClickButton.Left => Keys.LButton,
                ClickButton.Right => Keys.RButton, _ => Keys.MButton }))
                downButtons.Add(button);
    }

    private void Reset()
    {
        armed = false;
        timer.Stop();
        hooks.Clear();
        HooksFailed = false;
        foreach (var held in heldRuns)
            stopRun(held.Key, held.Value);
        heldRuns.Clear();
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
