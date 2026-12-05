using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Windows.Forms;

namespace KeyboardTyper.Checks;

internal static class TriggerChecks
{
    internal static void Run()
    {
        Check(!TriggerHooks.ShouldFire(TriggerKind.Key, TriggerHooks.KeyboardInjected) &&
            !TriggerHooks.ShouldFire(TriggerKind.MouseButton, TriggerHooks.MouseInjected) &&
            TriggerHooks.ShouldFire(TriggerKind.Key, 0) && TriggerHooks.ShouldFire(TriggerKind.MouseButton, 0),
            "Injected hooks were not filtered by source.");

        var active = new Dictionary<Guid, Guid>();
        var events = new List<string>();
        var logs = new List<string>();
        string? foreground = null;
        bool canRun = true;
        using var trigger = new MacroTriggers(IntPtr.Zero, () => canRun,
            (macro, key) =>
            {
                Check(key == Keys.None, "Raw trigger tried to wait for physical key-up before starting.");
                active.Add(macro.Id, Guid.NewGuid());
                events.Add("start " + macro.Name);
            },
            logs.Add, id => active.TryGetValue(id, out var run) ? run : (Guid?)null,
            (id, run) =>
            {
                if (!active.TryGetValue(id, out var executing) || executing != run)
                    return false;
                active.Remove(id);
                events.Add("stop");
                return true;
            },
            installHooks: false, foregroundImage: () => foreground);

        void Key(Keys key, bool down, bool modified = false) =>
            trigger.HandleInput(new TriggerHooks.TriggerEvent(TriggerKind.Key, down, key, modified: modified));
        void Mouse(bool down, bool modified = false) => trigger.HandleInput(
            new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, down, button: ClickButton.Left, modified: modified));
        void Click(Keys key) { Key(key, true); Key(key, false); }

        var press = Recipe("Press", TriggerKind.Key, Keys.W);
        var held = Recipe("Hold", TriggerKind.Key, Keys.H, TriggerMode.Hold);
        var toggle = Recipe("Toggle", TriggerKind.Key, Keys.T, TriggerMode.Toggle);
        var pointer = Recipe("Left", TriggerKind.MouseButton);
        var disabled = Recipe("Disabled", TriggerKind.Key, Keys.D);
        disabled.Enabled = false;
        trigger.Configure([press, held, toggle, pointer, disabled], enabled: true);

        Key(Keys.W, true, modified: true);
        Key(Keys.W, false);
        Click(Keys.D);
        Mouse(true, modified: true);
        Mouse(false);
        Check(events.Count == 0, "A disabled or modified trigger ran.");
        Key(Keys.W, true);
        Key(Keys.W, true);
        Key(Keys.W, false);
        Click(Keys.W);
        Check(events.SequenceEqual(new[] { "start Press" }) && logs.Count(m => m.Contains("已在运行")) == 1,
            "Press started twice or repeated while the key was held.");
        active.Remove(press.Id);

        held.Trigger!.TargetExe = "example.exe";
        Click(Keys.H);
        foreground = "EXAMPLE.EXE";
        Key(Keys.H, true);
        foreground = null;
        Key(Keys.H, false);
        Check(events.Skip(1).SequenceEqual(new[] { "start Hold", "stop" }), "Hold did not release its run after a focus change.");
        foreground = "example.exe";
        Key(Keys.H, true);
        active[held.Id] = Guid.NewGuid(); // Run started later from another entry point.
        int beforeUp = events.Count;
        Key(Keys.H, false);
        Check(events.Count == beforeUp && active.ContainsKey(held.Id), "Hold release stopped a replacement run.");
        Key(Keys.H, true); // Already running, so this physical hold does not own it either.
        Key(Keys.H, false);
        Check(active.ContainsKey(held.Id), "Hold release stopped a pre-existing run.");
        active.Remove(held.Id);
        Key(Keys.H, true);
        trigger.Configure([press, held, toggle, pointer, disabled], enabled: false);
        Check(!active.ContainsKey(held.Id), "Disarming leaked a run started by Hold.");

        trigger.Configure([press, held, toggle, pointer, disabled], enabled: true);
        int before = events.Count;
        Click(Keys.T);
        Click(Keys.T);
        Click(Keys.T);
        Mouse(true);
        Mouse(false);
        Check(events.Skip(before).SequenceEqual(new[] { "start Toggle", "stop", "start Toggle", "start Left" }),
            "Toggle or the bare left mouse button did not act as configured.");
        active.Clear();

        before = events.Count;
        for (int i = 0; i < 20; i++)
            Click(Keys.W);
        Check(events.Count == before + 1 && active.Count == 1, "Rapid presses accumulated instances.");
        active.Clear();
        canRun = false;
        Click(Keys.W);
        Check(active.Count == 0 && logs.Last().Contains("系统忙"), "A busy UI accepted a new trigger.");
        canRun = true;
        before = events.Count;
        trigger.Configure([press, held, toggle, pointer, disabled], enabled: false);
        Click(Keys.W);
        Click(Keys.H);
        Click(Keys.T);
        Mouse(true);
        Mouse(false);
        Check(events.Count == before, "Raw triggers responded with the master switch off.");

        var first = Recipe("甲宏", TriggerKind.Shortcut, Keys.F11);
        var second = Recipe("乙宏", TriggerKind.Shortcut, Keys.F11);
        foreach (TriggerKind kind in new[] { TriggerKind.Shortcut, TriggerKind.Key, TriggerKind.MouseButton })
        {
            first.Trigger!.Kind = second.Trigger!.Kind = kind;
            first.Trigger.Modifiers = second.Trigger.Modifiers = kind == TriggerKind.Shortcut ? Modifiers.Ctrl : 0;
            string? warning = MacroTrigger.ValidateTriggers([first, second]);
            Check(warning?.Contains("甲宏") == true && warning.Contains("乙宏"), "Conflict did not identify both macros.");
            second.Enabled = false;
            Check(MacroTrigger.ValidateTriggers([first, second]) == null, "Disabled recipe claimed the binding.");
            second.Enabled = true;
        }
        Check(held.Trigger is { } raw && raw.IsValid(), "Valid raw trigger was rejected.");
        held.Trigger!.Modifiers = Modifiers.Ctrl;
        Check(!held.Trigger.IsValid(), "Raw trigger accepted a modifier.");
        held.Trigger.Modifiers = 0;
        held.Trigger.Mode = (TriggerMode)99;
        Check(!held.Trigger.IsValid(), "Raw trigger accepted an unknown mode.");
        held.Trigger.Mode = TriggerMode.Hold;
        pointer.Trigger!.Button = (ClickButton)3;
        Check(!pointer.Trigger.IsValid(), "Unsupported mouse button was accepted.");
        pointer.Trigger.Button = ClickButton.Middle;

        var serializer = new DataContractJsonSerializer(typeof(MacroRecipe));
        foreach (int version in new[] { 1, 2 })
        {
            string old = "{\"Id\":\"f25a584d-1f93-45b1-a31d-2a7ce8107cd4\",\"Name\":\"Old\",\"Version\":" +
                version + ",\"Steps\":[{\"Kind\":3,\"Milliseconds\":200}],\"Trigger\":{\"Kind\":1,\"Modifiers\":2,\"Key\":122}}";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(old));
            var recipe = (MacroRecipe)serializer.ReadObject(stream)!;
            Check(recipe.Enabled && recipe.Trigger?.Kind == TriggerKind.Shortcut && recipe.Trigger.Key == Keys.F11,
                "A legacy recipe did not keep its enabled shortcut.");
            Check(MacroCode.ReadMacro(MacroCode.Write(recipe)).Enabled, "An enabled recipe did not round-trip.");
        }
        pointer.Enabled = false;
        pointer.Trigger.Mode = TriggerMode.Toggle;
        using (var stream = new MemoryStream())
        {
            serializer.WriteObject(stream, pointer);
            stream.Position = 0;
            var restored = (MacroRecipe)serializer.ReadObject(stream)!;
            Check(!restored.Enabled && restored.Trigger?.Button == ClickButton.Middle &&
                restored.Trigger.Mode == TriggerMode.Toggle, "Native persistence lost the disabled state or raw binding.");
        }
        var imported = MacroCode.ReadMacro(MacroCode.Write(pointer));
        Check(!imported.Enabled && imported.Trigger?.Button == ClickButton.Middle && imported.Trigger.Mode == TriggerMode.Toggle,
            "Portable macro code lost the disabled state or raw binding.");
        Console.WriteLine("M2-3 trigger filtering, Press/Hold/Toggle, conflicts, rapid presses and legacy settings passed.");
    }

    private static MacroRecipe Recipe(string name, TriggerKind kind, Keys key = Keys.None, TriggerMode mode = TriggerMode.Press) =>
        new() { Name = name, Steps = [new MacroStep { Kind = ActionKind.Wait, Milliseconds = 200 }],
            Trigger = new MacroTrigger { Kind = kind, Key = key, Mode = mode } };

    private static void Check(bool condition, string error)
    {
        if (!condition)
            throw new InvalidOperationException(error);
    }
}
