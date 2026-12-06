using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Windows.Forms;

namespace KeyboardTyper.Checks;

internal static class MacroInputChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    internal static void Run()
    {
        foreach (var kind in new[] { ActionKind.KeyDown, ActionKind.KeyUp, ActionKind.MouseDown, ActionKind.MouseUp,
            ActionKind.Move, ActionKind.Wheel, ActionKind.Drag })
        {
            var step = new MacroStep { Kind = kind, X = 20, Y = 40, Key = Keys.W, Delta = -360 };
            Check(step.IsValid(), $"Valid {kind} rejected.");
            using var dialog = new MacroStepDialog(step, kind, "ms");
            typeof(MacroStepDialog).GetMethod("ConfirmStep", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog, null);
            Check(dialog.Result?.Kind == kind, $"Editor lost action {kind}.");
            var copy = Copy(dialog.Result!);
            Check(copy.Kind == kind && (!step.IsPointer || (copy.X == 20 && copy.Y == 40)) &&
                (!step.IsKeyAction || copy.Key == Keys.W), $"Lost {kind} parameters.");
            if (step.IsKeyAction) step.Modifiers = (Modifiers)16;
            else if (kind == ActionKind.Wheel) step.Delta = 0;
            else if (kind == ActionKind.Drag) { step.FromX = step.X; step.FromY = step.Y; }
            else step.Coordinate = (ClickCoordinate)99;
            Check(!step.IsValid(), $"Invalid {kind} accepted.");
        }
        var chord = new MacroStep { Kind = ActionKind.Keys, Key = Keys.W, Hold = 60, Interval = 12, Repeat = 5, Unit = TimeUnit.Clock };
        var timing = new ClockSettings { Kind = ClockKind.Frames, Rate = 60 };
        var again = Copy(chord);
        Check(again.Repeat == 5 && again.Unit == TimeUnit.Clock &&
            timing.ToMilliseconds(again.Hold, again.Unit) == 1000 && timing.ToMilliseconds(again.Interval, again.Unit) == 200,
            "Clock-based hold and interval changed.");
        chord.Repeat = 0;
        Check(!chord.IsValid(), "Zero repetitions accepted.");

        const string legacy = """{"Id":"886e0fe0-628a-4623-8f71-4cb57d9fb14c","Name":"fixture","Steps":[{"Kind":3,"Units":5},{"Kind":1,"Key":87}]}""";
        var format = new DataContractJsonSerializer(typeof(MacroRecipe));
        MacroRecipe Read(string json)
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(json));
            return (MacroRecipe)format.ReadObject(input)!;
        }
        var recipe = Read(legacy);
        Check(recipe.Version == 2 && recipe.LockTarget && recipe.Steps[0].Unit == TimeUnit.Clock &&
            recipe.Steps[0].Duration == 5 && recipe.Steps[1].Repeat == 1, "v1 migration failed.");
        using var output = new MemoryStream();
        format.WriteObject(output, recipe);
        var reloaded = Read(Encoding.UTF8.GetString(output.ToArray()));
        Check(reloaded.Id == recipe.Id && MacroCode.Write(reloaded) == MacroCode.Write(recipe), "Second open changed legacy macro.");
        try
        {
            Read(legacy.Replace(":1,", ":99,"));
            throw new InvalidOperationException("Unknown stored action accepted.");
        }
        catch (SerializationException e) when (e.Message.Contains("第 2 步")) { }
        foreach (string type in new[] { "Mystery", "99", "Keys,Click", "" })
        {
            try
            {
                MacroCode.ReadMacro("""{"version":2,"macro":{"name":"test","steps":[{"type":"Wait","duration":1},{"type":"TYPE"}]}}""".Replace("TYPE", type));
                throw new InvalidOperationException("Unknown action code accepted.");
            }
            catch (FormatException e) when (e.Message.Contains("第 2 步")) { }
        }
        CheckBroker();
        CheckKeyboardEditor();
        Console.WriteLine("M1 action validation, time units, v1 migration, JSON round trips, input ownership and watchdog renewal passed.");
    }

    private static void CheckKeyboardEditor()
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        var dialogType = typeof(MacroStepDialog);
        var examples = new[]
        {
            (Keys.ControlKey, 0x001D0000, Keys.LControlKey), (Keys.ControlKey, 0x011D0000, Keys.RControlKey),
            (Keys.ShiftKey, 0x002A0000, Keys.LShiftKey), (Keys.ShiftKey, 0x00360000, Keys.RShiftKey),
            (Keys.Menu, 0x01380000, Keys.RMenu), (Keys.Capital, 0x003A0000, Keys.Capital),
            (Keys.Tab, 0x000F0000, Keys.Tab), (Keys.Escape, 0x00010000, Keys.Escape),
            (Keys.Enter, 0x001C0000, Keys.Enter), (Keys.Enter, 0x011C0000, MacroKeys.NumPadEnter),
            (Keys.End, 0x004F0000, Keys.NumPad1), (Keys.End, 0x014F0000, Keys.End),
        };
        foreach (var (messageKey, flags, expected) in examples)
        {
            using var dialog = new MacroStepDialog(null, ActionKind.Keys, "ms");
            dialogType.GetMethod("SetKeyCapture", instance)!.Invoke(dialog, [true]);
            int message = messageKey == Keys.Menu ? 0x0104 : 0x0100;
            var down = Message.Create(dialog.Handle, message, (IntPtr)messageKey, (IntPtr)flags);
            var up = Message.Create(dialog.Handle, message + 1, (IntPtr)messageKey, (IntPtr)(flags | unchecked((int)0xC0000000)));
            Check(dialog.PreFilterMessage(ref down) && dialog.PreFilterMessage(ref up) && !dialog.PreFilterMessage(ref down),
                $"Recording {expected} did not consume just the pressed and released events.");
            dialogType.GetMethod("ConfirmStep", instance)!.Invoke(dialog, null);
            Check(dialog.Result is { Modifiers: 0 } result && result.Key == expected && Copy(result).Key == expected,
                $"Single-key capture or JSON round-trip changed {expected}.");
        }

        var existing = new MacroStep { Kind = ActionKind.KeyDown, Modifiers = Modifiers.Ctrl | Modifiers.Shift, Key = Keys.Tab };
        using (var dialog = new MacroStepDialog(existing, existing.Kind, "ms"))
        {
            var picker = (MacroKeyPicker)dialogType.GetField("keys", instance)!.GetValue(dialog)!;
            Check(picker.IsCombination, "A saved combination opened in single-key mode.");
            dialogType.GetMethod("ConfirmStep", instance)!.Invoke(dialog, null);
            Check(dialog.Result?.Key == existing.Key && dialog.Result.Modifiers == existing.Modifiers,
                "Editing a saved combination changed its keys.");
        }

        foreach (var (input, expectedScan, extended) in new[]
        {
            (MacroKeys.NumPadEnter, 0x1C, true), (Keys.Enter, 0x1C, false),
            (Keys.RControlKey, 0x1D, true), (Keys.RShiftKey, 0x36, false),
            (Keys.RMenu, 0x38, true), (Keys.Capital, 0x3A, false), (Keys.Tab, 0x0F, false),
        })
        {
            var native = WindowsInput.KeyInput(input, false).Data.Keyboard;
            Check(native.VirtualKey == 0 && native.Scan == expectedScan && native.Flags == (extended ? 11u : 10u),
                $"Wrong Windows key-up encoding for {input}.");
        }
        var keypad = new MacroStep { Kind = ActionKind.KeyUp, Key = MacroKeys.NumPadEnter };
        var serializer = new DataContractJsonSerializer(typeof(MacroStep));
        using var stored = new MemoryStream();
        serializer.WriteObject(stored, keypad);
        stored.Position = 0;
        Check(((MacroStep)serializer.ReadObject(stored)!).Key == keypad.Key, "Library storage lost the keypad Enter identity.");
        Check(!new MacroStep { Kind = ActionKind.Keys, Key = Keys.LButton }.IsValid(), "Mouse buttons were accepted as keys.");
        foreach (var (button, mouseData) in new[] { (ClickButton.XButton1, 1u), (ClickButton.XButton2, 2u) })
        {
            var click = new MacroStep { Kind = ActionKind.Click, Button = button, Coordinate = ClickCoordinate.CurrentPosition };
            var copy = Copy(click);
            Check(copy.Button == button && copy.UsesCurrentPointer, "A side button at the current position did not round-trip.");
            var down = WindowsInput.ButtonInput(button, true).Data.Mouse;
            var up = WindowsInput.ButtonInput(button, false).Data.Mouse;
            Check(down.Flags == 0x0080 && up.Flags == 0x0100 && down.MouseData == mouseData && up.MouseData == mouseData,
                "Side-button native packets lost their button identity or edge.");
        }
        Console.WriteLine("Standalone keyboard capture, key locations, stored chords and Windows input encoding passed.");
    }

    private static MacroStep Copy(MacroStep step) => MacroCode.ReadMacro(MacroCode.Write(
        new MacroRecipe { Name = "test", Steps = [step] })).Steps.Single();

    private static void CheckBroker()
    {
        var events = new List<string>();
        long time = 0;
        bool rejectRelease = false;
        using var broker = new InputBroker((key, down) =>
        {
            if (!down && rejectRelease) return false;
            events.Add($"{key}:{down}");
            return true;
        }, (button, down) => { events.Add($"{button}:{down}"); return true; }, () => time);
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var faults = new List<string>();
        broker.Fault += faults.Add;
        Check(broker.PressKey(a, Keys.W) && !broker.PressKey(a, Keys.W) && broker.PressKey(b, Keys.W), "Duplicate press accounting.");
        broker.ReleaseOwner(a);
        Check(events.SequenceEqual(new[] { "W:True" }), "First release lifted a shared key.");
        Check(broker.PressButton(b, ClickButton.Left), "Button press failed.");
        rejectRelease = true;
        Check(!broker.ReleaseOwner(b) && faults.Count == 1, "Failure was not reported.");
        rejectRelease = false;
        Check(broker.ReleaseAll() && events.SequenceEqual(new[] { "W:True", "Left:True", "Left:False", "W:False" }),
            "Failed release was not retried.");
        Check(!broker.HoldsKey(Keys.W) && !broker.HoldsButton(ClickButton.Left), "Released inputs still reported as held.");
        Check(broker.PressKey(a, Keys.W) && broker.HoldsKey(Keys.W), "Held key was not detected.");
        Check(broker.PressButton(a, ClickButton.Right) && broker.HoldsButton(ClickButton.Right), "Held button was not detected.");

        faults.Clear();
        events.Clear();
        for (int i = 0; i < 12; i++)
        {
            time += 5000;
            broker.Touch(a);
            broker.InspectHolds();
        }
        Check(time == 60000 && broker.HoldsKey(Keys.W) && broker.HoldsButton(ClickButton.Right) &&
            faults.Count == 0 && events.Count == 0, "Renewing a hold released or injected input.");

        broker.ConfigureWatchdog(65000);
        time += 65001;
        broker.InspectHolds();
        Check(!broker.HoldsKey(Keys.W) && !broker.HoldsButton(ClickButton.Right) &&
            events.SequenceEqual(new[] { "W:False", "Right:False" }) &&
            faults.Single().Contains("65 秒"), "Configurable watchdog did not use its new threshold.");
        broker.ConfigureWatchdog(15000);

        faults.Clear();
        Check(broker.PressKey(a, Keys.W) && broker.PressKey(b, Keys.W) &&
            broker.PressButton(b, ClickButton.Left), "Could not set up two owners.");
        time += 10000;
        broker.Touch(a);
        time += 5001;
        broker.InspectHolds();
        Check(broker.HoldsKey(Keys.W) && !broker.HoldsButton(ClickButton.Left) && faults.Count == 1,
            "Renewing one owner also renewed another or released the shared key.");
        broker.ReleaseOwner(a);
        Check(!broker.HoldsKey(Keys.W), "Expired owner still held its share of the key.");

        events.Clear();
        Check(broker.SetChord(a, 0, Keys.ControlKey, true) && broker.HoldsKey(Keys.LControlKey) &&
            broker.SetChord(a, 0, Keys.LControlKey, false) && !broker.HoldsKey(Keys.ControlKey) &&
            events.SequenceEqual(new[] { "LControlKey:True", "LControlKey:False" }),
            "Generic and left Ctrl were treated as different held keys.");
        Check(WindowsInput.Chord(Modifiers.Ctrl, Keys.LControlKey).SequenceEqual(new[] { Keys.LControlKey }),
            "A chord sent the same physical modifier twice.");
    }
}
