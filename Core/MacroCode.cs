using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Windows.Forms;

namespace KeyboardTyper;

internal static class MacroCode
{
    private static readonly DataContractJsonSerializer Format = new(typeof(Document));

    internal static string Write(MacroRecipe macro) => Write(new Document { Macro = Entry.From(macro) });
    internal static string Write(MacroScheme scheme) => Write(new Document
    {
        Scheme = new Plan
        {
            Name = scheme.Name,
            Macros = scheme.Macros.Select(Entry.From).ToList(),
            GShiftTrigger = scheme.GShiftTrigger is MacroTrigger shift ? TriggerData.From(shift) : null,
        },
    });

    private static string Write(Document document)
    {
        using var stream = new MemoryStream();
        using (var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, Encoding.UTF8, false, true, "  "))
            Format.WriteObject(writer, document);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    internal static MacroRecipe ReadMacro(string source)
    {
        var file = Read(source);
        if (file.Macro is not Entry macro || file.Scheme is not null)
            throw new FormatException("请提供单个宏的代码。");
        return macro.Build(file.Version);
    }

    internal static MacroScheme ReadScheme(string source)
    {
        var file = Read(source);
        if (file.Scheme is not Plan scheme || file.Macro is not null)
            throw new FormatException("请提供一个宏方案的代码。");
        var result = new MacroScheme
        {
            Name = scheme.Name?.Trim() ?? "",
            Macros = scheme.Macros?.Select(
                entry => entry?.Build(file.Version) ?? throw new FormatException("方案中的宏不能为空。")).ToList() ?? [],
            GShiftTrigger = scheme.GShiftTrigger?.Build(),
        };
        return result.IsValid() ? result : throw new FormatException("方案名称、G-Shift 键或宏列表无效。");
    }

    private static Document Read(string source)
    {
        if (source.Length > 2_000_000)
            throw new FormatException("代码超出 200 万字符。");
        try
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(source.TrimStart('\uFEFF')));
            var doc = (Document?)Format.ReadObject(stream);
            return doc is { Version: 1 or 2 } ? doc : throw new FormatException("宏代码版本不受支持，请使用版本 1 或 2。");
        }
        catch (Exception error) when (error is SerializationException or System.Xml.XmlException)
        {
            throw new FormatException("JSON 格式或字段类型有误。", error);
        }
    }

    private static T Parse<T>(string? value, T fallback) where T : struct =>
        string.IsNullOrEmpty(value) ? fallback : Enum.TryParse(value, true, out T result) ? result :
            throw new FormatException($"无法识别 {typeof(T).Name} 值 {value}。");

    private static Keys ParseKey(string? value) => string.Equals(value, nameof(MacroKeys.NumPadEnter), StringComparison.OrdinalIgnoreCase)
        ? MacroKeys.NumPadEnter : Parse(value, Keys.None);

    [DataContract]
    private sealed class Document
    {
        [DataMember(Name = "version", Order = 0)] public int Version { get; set; } = 2;
        [OnDeserializing] private void LegacyVersion(StreamingContext _) => Version = 1;
        [DataMember(Name = "macro", Order = 1, EmitDefaultValue = false)] public Entry? Macro { get; set; }
        [DataMember(Name = "scheme", Order = 2, EmitDefaultValue = false)] public Plan? Scheme { get; set; }
    }

    [DataContract]
    private sealed class Plan
    {
        [DataMember(Name = "name", Order = 0)] public string? Name { get; set; }
        [DataMember(Name = "macros", Order = 1)] public List<Entry>? Macros { get; set; }
        [DataMember(Name = "gShiftTrigger", Order = 2, EmitDefaultValue = false)] public TriggerData? GShiftTrigger { get; set; }
    }

    [DataContract]
    private sealed class Entry
    {
        [DataMember(Name = "name", Order = 0)] public string? Name { get; set; }
        [DataMember(Name = "clock", Order = 1, EmitDefaultValue = false)] public ClockData? Clock { get; set; }
        [DataMember(Name = "trigger", Order = 2, EmitDefaultValue = false)] public TriggerData? Trigger { get; set; }
        [DataMember(Name = "steps", Order = 3)] public List<StepData>? Steps { get; set; }
        [DataMember(Name = "favorite", EmitDefaultValue = false)] public bool Favorite { get; set; }
        [DataMember(Name = "enabled", EmitDefaultValue = false)] public bool? Enabled { get; set; }

        [DataMember(Name = "lockTarget", EmitDefaultValue = false)] public bool LockTarget { get; set; }

        internal static Entry From(MacroRecipe macro) => new()
        {
            Name = macro.Name,
            Clock = macro.Timing is ClockSettings timing ? new ClockData
            {
                Type = timing.Kind.ToString(), Rate = timing.Rate, CounterFile = timing.CounterPath,
            } : null,
            Trigger = macro.Trigger is MacroTrigger trigger ? TriggerData.From(trigger) : null,
            Steps = macro.Steps.Select(StepData.From).ToList(),
            Favorite = macro.Favorite, LockTarget = macro.LockTarget, Enabled = macro.Enabled ? null : false,
        };

        internal MacroRecipe Build(int version)
        {
            var result = new MacroRecipe
            {
                Name = Name?.Trim() ?? "",
                Timing = Clock is ClockData clock ? new ClockSettings
                {
                    Kind = Parse(clock.Type, ClockKind.Milliseconds), Rate = clock.Rate ?? 60,
                    CounterPath = clock.CounterFile,
                } : null,
                Trigger = Trigger?.Build(),
                Steps = Steps?.Select((step, i) => BuildStep(step, $"第 {i + 1} 步", version)).ToList() ?? [],
                Favorite = Favorite, LockTarget = version == 1 || LockTarget, Enabled = Enabled ?? true,
            };
            if (result.Validate() is string error)
                throw new FormatException(error);
            return result;
        }
    }

    private static MacroStep BuildStep(StepData? data, string position, int version, bool insideLane = false)
    {
        try
        {
            var step = data?.Build(version, insideLane) ?? throw new FormatException("步骤不能为空。");
            if (!step.IsValid())
                throw new FormatException("动作类型或参数无效。");
            return step;
        }
        catch (FormatException error)
        {
            throw new FormatException($"{position}：{error.Message}", error);
        }
    }

    [DataContract]
    private sealed class ClockData
    {
        [DataMember(Name = "type")] public string? Type { get; set; }
        [DataMember(Name = "rate", EmitDefaultValue = false)] public double? Rate { get; set; }
        [DataMember(Name = "counterFile", EmitDefaultValue = false)] public string? CounterFile { get; set; }
    }

    [DataContract]
    private sealed class TriggerData
    {
        [DataMember(Name = "type")] public string? Type { get; set; }
        [DataMember(Name = "modifiers", EmitDefaultValue = false)] public string? Modifiers { get; set; }
        [DataMember(Name = "key", EmitDefaultValue = false)] public string? Key { get; set; }
        [DataMember(Name = "seconds", EmitDefaultValue = false)] public int? Seconds { get; set; }
        [DataMember(Name = "minuteOfDay", EmitDefaultValue = false)] public int? MinuteOfDay { get; set; }
        [DataMember(Name = "target", EmitDefaultValue = false)] public string? Target { get; set; }
        [DataMember(Name = "mode", EmitDefaultValue = false)] public string? Mode { get; set; }
        [DataMember(Name = "button", EmitDefaultValue = false)] public string? Button { get; set; }
        [DataMember(Name = "gShift", EmitDefaultValue = false)] public bool GShift { get; set; }

        internal static TriggerData From(MacroTrigger trigger) => new()
        {
            Type = trigger.Kind.ToString(),
            Modifiers = trigger.Modifiers == 0 ? null : trigger.Modifiers.ToString(),
            Key = trigger.Key == Keys.None ? null : MacroKeys.CodeName(trigger.Key),
            Seconds = trigger.Seconds,
            MinuteOfDay = trigger.MinuteOfDay,
            Target = trigger.TargetExe,
            Mode = trigger.Mode == TriggerMode.Press ? null : trigger.Mode.ToString(),
            Button = trigger.Kind == TriggerKind.MouseButton ? trigger.Button.ToString() : null,
            GShift = trigger.IsInputBinding && trigger.GShift,
        };

        internal MacroTrigger Build() => new()
        {
            Kind = Parse(Type, TriggerKind.Manual),
            Modifiers = Parse<Modifiers>(Modifiers, 0),
            Key = ParseKey(Key),
            Seconds = Seconds ?? 60,
            MinuteOfDay = MinuteOfDay ?? 540,
            TargetExe = Target,
            Mode = Parse(Mode, TriggerMode.Press),
            Button = Parse(Button, TriggerButton.Left),
            GShift = GShift,
        };
    }

    [DataContract]
    private sealed class StepData
    {
        [DataMember(Name = "type", Order = 0)] public string? Type { get; set; }
        [DataMember(Name = "text", EmitDefaultValue = false)] public string? Text { get; set; }
        [DataMember(Name = "variable", EmitDefaultValue = false)] public string? Variable { get; set; }
        [DataMember(Name = "model", EmitDefaultValue = false)] public string? Model { get; set; }
        [DataMember(Name = "prompt", EmitDefaultValue = false)] public string? Prompt { get; set; }
        [DataMember(Name = "key", EmitDefaultValue = false)] public string? Key { get; set; }
        [DataMember(Name = "modifiers", EmitDefaultValue = false)] public string? Modifiers { get; set; }
        [DataMember(Name = "button", EmitDefaultValue = false)] public string? Button { get; set; }
        [DataMember(Name = "coordinate", EmitDefaultValue = false)] public string? Coordinate { get; set; }
        [DataMember(Name = "x", EmitDefaultValue = false)] public int? X { get; set; }
        [DataMember(Name = "y", EmitDefaultValue = false)] public int? Y { get; set; }
        [DataMember(Name = "duration", EmitDefaultValue = false)] public int? Duration { get; set; }
        [DataMember(Name = "repeat", EmitDefaultValue = false)] public int? Repeat { get; set; }
        [DataMember(Name = "executable", EmitDefaultValue = false)] public string? Executable { get; set; }

        [DataMember(Name = "hold", EmitDefaultValue = false)] public int? Hold { get; set; }
        [DataMember(Name = "interval", EmitDefaultValue = false)] public int? Interval { get; set; }
        [DataMember(Name = "unit", EmitDefaultValue = false)] public TimeUnit? Unit { get; set; }
        [DataMember(Name = "delta", EmitDefaultValue = false)] public int? Delta { get; set; }
        [DataMember(Name = "fromX", EmitDefaultValue = false)] public int? FromX { get; set; }
        [DataMember(Name = "fromY", EmitDefaultValue = false)] public int? FromY { get; set; }
        [DataMember(Name = "units", EmitDefaultValue = false)] public int? Units { get; set; }
        [DataMember(Name = "lanes", EmitDefaultValue = false)] public List<List<StepData>>? Lanes { get; set; }
        internal static StepData From(MacroStep step) => new()
        {
            Type = step.Kind.ToString(), Text = string.IsNullOrEmpty(step.Text) ? null : step.Text,
            Variable = step.Variable, Model = step.Model, Prompt = step.Prompt,
            Key = step.IsKeyAction ? MacroKeys.CodeName(step.Key) : null,
            Modifiers = step.Modifiers == 0 ? null : step.Modifiers.ToString(),
            Button = step.IsPointer ? step.Button.ToString() : null,
            Coordinate = step.IsPointer ? step.Coordinate.ToString() : null,
            X = step.IsPointer ? step.X : null,
            Y = step.IsPointer ? step.Y : null,
            Duration = step.Kind is ActionKind.Wait or ActionKind.Move or ActionKind.Drag ? step.Duration : null,
            Repeat = step.Kind == ActionKind.LoopStart ? step.Repetitions : step.IsRepeatable && step.Repeat != 1 ? step.Repeat : null,
            Hold = step.Hold == 0 ? null : step.Hold, Interval = step.Interval == 0 ? null : step.Interval,
            Unit = step.Unit == TimeUnit.Clock ? step.Unit : null,
            Delta = step.Kind == ActionKind.Wheel ? step.Delta : null,
            FromX = step.Kind == ActionKind.Drag ? step.FromX : null, FromY = step.Kind == ActionKind.Drag ? step.FromY : null,
            Executable = step.Executable,
            Lanes = step.Kind == ActionKind.Parallel ? step.Lanes?.Select(lane => lane.Select(From).ToList()).ToList() : null,
        };

        internal MacroStep Build(int version, bool insideLane)
        {
            if (string.IsNullOrWhiteSpace(Type))
                throw new FormatException("每个动作都需要 type。");
            if (Type!.Contains(",") || !Enum.TryParse(Type, true, out ActionKind kind) ||
                !Enum.IsDefined(typeof(ActionKind), kind))
                throw new FormatException($"无法识别动作类型 {Type}。");
            List<List<MacroStep>>? lanes = null;
            if (kind == ActionKind.Parallel)
            {
                if (insideLane)
                    throw new FormatException("不能再嵌套并行组。");
                if (Lanes is not { Count: >= 2 and <= 8 })
                    throw new FormatException("并行组需要 2–8 条轨。");
                lanes = Lanes.Select((lane, index) =>
                {
                    if (lane is not { Count: >= 1 and <= 200 })
                        throw new FormatException($"第 {index + 1} 轨需要 1–200 个动作。");
                    return lane.Select((child, step) =>
                        BuildStep(child, $"第 {index + 1} 轨，第 {step + 1} 步", version, insideLane: true)).ToList();
                }).ToList();
            }
            return new MacroStep
            {
                Kind = kind, Text = Text ?? "", Variable = Variable, Lanes = lanes,
                Model = Model, Prompt = Prompt,
                Key = ParseKey(Key),
                Modifiers = Parse<Modifiers>(Modifiers, 0), Button = Parse(Button, ClickButton.Left),
                Coordinate = Parse(Coordinate, ClickCoordinate.Screen),
                X = X ?? 0, Y = Y ?? 0, Milliseconds = Duration ?? 0, Units = Units ?? 0,
                Unit = version == 1 && (Units ?? Duration ?? 0) != 0 ? TimeUnit.Clock : Unit ?? TimeUnit.Milliseconds,
                Hold = Hold ?? 0, Interval = Interval ?? 0, Delta = Delta ?? 0,
                FromX = FromX ?? 0, FromY = FromY ?? 0,
                Repeat = kind is ActionKind.Keys or ActionKind.Click ? Repeat ?? 1 : 1,
                Repetitions = kind == ActionKind.LoopStart ? Repeat ?? 0 : 0, Executable = Executable,
            };
        }
    }
}
