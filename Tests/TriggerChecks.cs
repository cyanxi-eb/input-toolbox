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
        CheckInterception();
        CheckUnifiedRecording();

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
            new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, down, button: TriggerButton.Left, modified: modified));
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
        pointer.Trigger!.Button = (TriggerButton)99;
        Check(!pointer.Trigger.IsValid(), "Unsupported mouse button was accepted.");
        pointer.Trigger.Button = TriggerButton.Middle;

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
            Check(!restored.Enabled && restored.Trigger?.Button == TriggerButton.Middle &&
                restored.Trigger.Mode == TriggerMode.Toggle, "Native persistence lost the disabled state or raw binding.");
        }
        var imported = MacroCode.ReadMacro(MacroCode.Write(pointer));
        Check(!imported.Enabled && imported.Trigger?.Button == TriggerButton.Middle && imported.Trigger.Mode == TriggerMode.Toggle,
            "Portable macro code lost the disabled state or raw binding.");
        var keypad = Recipe("Numpad Enter", TriggerKind.Key, MacroKeys.NumPadEnter, TriggerMode.Hold);
        Check(MacroCode.ReadMacro(MacroCode.Write(keypad)).Trigger?.Key == MacroKeys.NumPadEnter,
            "The keypad Enter trigger did not round-trip distinctly.");
        var g502 = Recipe("G502", TriggerKind.MouseButton, mode: TriggerMode.Hold);
        g502.Trigger!.Button = TriggerButton.G502G9;
        Check(MacroCode.ReadMacro(MacroCode.Write(g502)).Trigger?.Button == TriggerButton.G502G9,
            "The G502 binding did not round-trip.");
        trigger.Configure([keypad, g502], enabled: true);
        int beforeExtras = events.Count;
        Click(Keys.Enter);
        Click(MacroKeys.NumPadEnter);
        trigger.HandleInput(new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, true, button: TriggerButton.G502G9));
        trigger.HandleInput(new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, false, button: TriggerButton.G502G9));
        Check(events.Skip(beforeExtras).SequenceEqual(new[] { "start Numpad Enter", "stop", "start G502", "stop" }),
            "A keypad or G502 trigger had lost its own press and release edges.");
        var wheel = Recipe("Wheel", TriggerKind.MouseButton, mode: TriggerMode.Hold);
        wheel.Trigger!.Button = TriggerButton.WheelLeft;
        Check(!wheel.Trigger.IsValid(), "An impulse-only scroll accepted Hold.");
        wheel.Trigger.Mode = TriggerMode.Press;
        trigger.Configure([wheel], enabled: true);
        var pulse = TriggerHooks.DecodeMouse(0x020E, 0xFF880000)!.Value;
        beforeExtras = events.Count;
        trigger.HandleInput(pulse);
        active.Remove(wheel.Id);
        trigger.HandleInput(pulse);
        Check(events.Skip(beforeExtras).SequenceEqual(new[] { "start Wheel", "start Wheel" }),
            "A scroll retained a held state and blocked a subsequent scroll.");
        Check(MacroTrigger.ValidateTriggers([Recipe("generic", TriggerKind.Key, Keys.ControlKey),
            Recipe("left", TriggerKind.Key, Keys.LControlKey)]) is not null, "Generic and left Ctrl conflict was missed.");
        Console.WriteLine("M2-3 trigger decoding, interception, Press/Hold/Toggle, G502 routing, and legacy settings passed.");
    }

    private static void CheckInterception()
    {
        Check(TriggerHooks.DecodeKey((uint)Keys.ControlKey, 0x1D, 1) == Keys.RControlKey &&
            TriggerHooks.DecodeKey((uint)Keys.Enter, 0x1C, 1) == MacroKeys.NumPadEnter &&
            TriggerHooks.DecodeKey((uint)Keys.Home, 0x47, 0) == Keys.NumPad7 &&
            TriggerHooks.DecodeKey((uint)Keys.Home, 0x47, 1) == Keys.Home,
            "The low-level hook lost keyboard key positions.");
        var sideDown = TriggerHooks.DecodeMouse(0x020B, 0x00020000)!.Value;
        var sideUp = TriggerHooks.DecodeMouse(0x020C, 0x00020000)!.Value;
        Check(sideDown.Button == TriggerButton.XButton2 && sideDown.Down && sideUp.Button == TriggerButton.XButton2 && !sideUp.Down &&
            TriggerHooks.DecodeMouse(0x020B, 0x00010000)?.Button == TriggerButton.XButton1 &&
            TriggerHooks.DecodeMouse(0x020A, 0x00780000)?.Button == TriggerButton.WheelUp &&
            TriggerHooks.DecodeMouse(0x020E, 0xFF880000)?.Button == TriggerButton.WheelLeft,
            "The low-level hook lost XBUTTON or wheel direction information.");

        var route = new List<(bool Down, bool Released)>();
        bool armed = true, inScope = false;
        using var hooks = new TriggerHooks(() => armed, (input, released) => route.Add((input.Down, released)),
            bound: input => input.Button == TriggerButton.XButton2, intercept: (_, _) => inScope);
        Check(!hooks.Receive(sideDown), "An out-of-scope press was intercepted.");
        inScope = true;
        Check(!hooks.Receive(sideDown) && !hooks.Receive(sideUp), "A partly passed-through press was intercepted after scope changed.");
        Check(hooks.Receive(sideDown) && hooks.Receive(sideDown), "An in-scope press or its repeat was passed through.");
        Check(hooks.Receive(sideUp), "The release of an intercepted press was passed through.");
        hooks.Drain();
        Check(route.SequenceEqual(new[] { (true, true), (false, false) }), "The hook queued a duplicate or lost one edge.");
        route.Clear();
        Check(hooks.Receive(sideDown), "A completed press blocked a later binding.");
        armed = false;
        Check(hooks.Receive(sideUp), "Disarming leaked the key-up of an intercepted press.");
        hooks.Drain();
        Check(route.Count == 0, "Disarming left a queued press eligible to run.");

        var registeredCombo = new List<TriggerHooks.TriggerEvent>();
        using var combiningHooks = new TriggerHooks(() => true, (input, _) => registeredCombo.Add(input),
            bound: input => input.Kind == TriggerKind.Shortcut || input.Key == Keys.LControlKey, intercept: (_, _) => true);
        var ctrl = new TriggerHooks.TriggerEvent(TriggerKind.Key, true, Keys.LControlKey);
        var ctrlTab = new TriggerHooks.TriggerEvent(TriggerKind.Key, true, Keys.Tab, modifiers: Modifiers.Ctrl);
        Check(combiningHooks.Receive(ctrl) && combiningHooks.Receive(ctrlTab), "A standalone Ctrl prevented the registered combination.");
        combiningHooks.Drain();
        Check(registeredCombo.Any(input => input.Kind == TriggerKind.Shortcut && input.Key == Keys.Tab && input.Modifiers == Modifiers.Ctrl),
            "The registered chord was not routed after its modifier was intercepted.");

        var original = Enumerable.Range(1, TriggerInput.G502SlotCount).Select(i => (byte)i).ToArray();
        var g9 = TriggerInput.G502Slot(TriggerButton.G502G9);
        var mapping = G502ButtonSession.BuildMapping(original, (1 << g9) | 1);
        Check(mapping[g9] == 0 && original[g9] != 0 && mapping[0] == 1 &&
            mapping.Where((_, i) => i != g9).SequenceEqual(original.Where((_, i) => i != g9)),
            "The device mapping touched buttons outside the selected physical slot.");
    }

    private static void CheckUnifiedRecording()
    {
        static TriggerHooks.TriggerEvent Key(Keys key, bool down) => new(TriggerKind.Key, down, key);

        foreach (var key in new[] { Keys.RControlKey, Keys.LShiftKey, Keys.Capital, Keys.Tab, Keys.LWin })
        {
            var recording = new TriggerRecording();
            Check(recording.Read(Key(key, true), true) && recording.Result is null &&
                recording.Read(Key(key, false), true) && recording.Result is { Kind: TriggerKind.Key, Modifiers: 0 } single && single.Key == key,
                $"Recording {key} alone did not produce a standalone shortcut.");
        }

        var combination = new TriggerRecording();
        combination.Read(Key(Keys.RControlKey, true), true);
        combination.Read(Key(Keys.LShiftKey, true), true);
        combination.Read(Key(Keys.Tab, true), true);
        combination.Read(Key(Keys.RControlKey, false), true);
        combination.Read(Key(Keys.Tab, false), true);
        Check(combination.Result is null, "Combination recording ended before all captured keys were released.");
        combination.Read(Key(Keys.LShiftKey, false), true);
        Check(combination.Result is { Kind: TriggerKind.Shortcut, Key: Keys.Tab, Modifiers: Modifiers.Ctrl | Modifiers.Shift },
            "Control+Shift+Tab was not captured in the same recording path as a single key.");

        var overlap = new TriggerRecording();
        overlap.Read(Key(Keys.A, true), true);
        overlap.Read(Key(Keys.B, true), true);
        overlap.Read(Key(Keys.B, false), true);
        overlap.Read(Key(Keys.A, false), true);
        Check(overlap.Result is null && overlap.Feedback is not null, "Overlapping letters silently saved a different shortcut.");
        overlap.Read(Key(Keys.A, true), true);
        overlap.Read(Key(Keys.A, false), true);
        Check(overlap.Result is { Key: Keys.A, Modifiers: 0 }, "Recording could not recover after an unsupported chord.");

        var mouse = new TriggerRecording();
        var side = new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, true, button: TriggerButton.XButton1);
        Check(!mouse.Read(side, false) && mouse.Read(side, true) && mouse.Read(
            new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, false, button: side.Button), false) &&
            mouse.Result is { Kind: TriggerKind.MouseButton, Button: TriggerButton.XButton1 }, "Mouse recording lost focus or its release edge.");

        var legacy = TriggerBinding.FromRegistryValue(((int)(Modifiers.Ctrl | Modifiers.Alt) << 16) | (int)Keys.F8);
        var singleRegistry = TriggerBinding.FromRegistryValue((int)Keys.Tab);
        var mouseRegistry = TriggerBinding.FromRegistryValue((1 << 28) | (int)TriggerButton.XButton1);
        Check(legacy.IsValid && legacy.Matches(new TriggerBinding(Keys.F8, Modifiers.Ctrl | Modifiers.Alt)) &&
            singleRegistry.IsValid && singleRegistry.Matches(new TriggerBinding(Keys.Tab)) &&
            mouseRegistry.IsValid && mouseRegistry.Matches(new TriggerBinding(Keys.None, button: TriggerButton.XButton1)),
            "Global shortcut settings lost legacy or standalone bindings.");

        var combinationTrigger = combination.Result!.Value.ToTrigger();
        using var dialog = new MacroSettingsDialog(null, combinationTrigger, false, true);
        const System.Reflection.BindingFlags members = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var picker = (TriggerBindingPicker)typeof(MacroSettingsDialog).GetField("binding", members)!.GetValue(dialog)!;
        Check(picker.Value is { } existing && existing.Matches(combination.Result.Value), "The trigger editor did not preload an existing chord.");
        picker.Value = mouse.Result;
        typeof(MacroSettingsDialog).GetMethod("Confirm", members)!.Invoke(dialog, null);
        Check(dialog.Trigger is { Kind: TriggerKind.MouseButton, Button: TriggerButton.XButton1 },
            "The trigger editor did not save a mouse key into the same field as the existing chord.");
        Console.WriteLine("Unified shortcut recording, editor, and legacy registry decoding passed.");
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
