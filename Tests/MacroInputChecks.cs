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
                (!step.IsChord || copy.Key == Keys.W), $"Lost {kind} parameters.");
            if (step.IsChord) step.Modifiers = (Modifiers)16;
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
        Console.WriteLine("M1 action validation, time units, v1 migration, JSON round trips, input ownership and watchdog renewal passed.");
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
    }
}
