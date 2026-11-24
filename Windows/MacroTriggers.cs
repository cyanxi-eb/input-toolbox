using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class MacroTriggers(IntPtr owner, Func<bool> canRun, Action<MacroRecipe, Keys> run,
    Action<string> record) : IDisposable
{
    private readonly Timer timer = new() { Interval = 250 };
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Dictionary<int, MacroRecipe> shortcuts = new();
    private readonly List<Entry> others = [];
    private InputTarget seen;
    private long lastPulse;
    private DateTime lastWall;
    private int nextId = 100;
    private bool wired;

    internal int Configure(IEnumerable<MacroRecipe> recipes, bool enabled)
    {
        Reset();
        if (!enabled)
            return 0;

        if (!wired)
        {
            timer.Tick += (_, _) => Check();
            wired = true;
        }
        int failures = 0;
        lastPulse = clock.ElapsedMilliseconds;
        lastWall = DateTime.Now;
        seen = WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow());
        foreach (var recipe in recipes)
        {
            if (recipe.Trigger is not MacroTrigger trigger || trigger.Kind == TriggerKind.Manual)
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
            else
            {
                others.Add(new Entry(recipe, trigger, lastPulse + trigger.Seconds * 1000L));
            }
        }
        if (others.Count > 0)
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

    private void Reset()
    {
        timer.Stop();
        foreach (int id in shortcuts.Keys)
            WindowsInput.UnregisterHotKey(owner, id);
        shortcuts.Clear();
        others.Clear();
    }

    public void Dispose()
    {
        Reset();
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
