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
        Scheme = new Plan { Name = scheme.Name, Macros = scheme.Macros.Select(Entry.From).ToList() },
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
        return macro.Build();
    }

    internal static MacroScheme ReadScheme(string source)
    {
        var file = Read(source);
        if (file.Scheme is not Plan scheme || file.Macro is not null)
            throw new FormatException("请提供一个宏方案的代码。");
        var result = new MacroScheme { Name = scheme.Name?.Trim() ?? "", Macros = scheme.Macros?.Select(
            entry => entry?.Build() ?? throw new FormatException("方案中的宏不能为空。")).ToList() ?? [] };
        return result.IsValid() ? result : throw new FormatException("方案名称或宏列表无效。");
    }

    private static Document Read(string source)
    {
        if (source.Length > 2_000_000)
            throw new FormatException("代码超出 200 万字符。");
        try
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(source.TrimStart('\uFEFF')));
            var doc = (Document?)Format.ReadObject(stream);
            return doc is { Version: 1 } ? doc : throw new FormatException("代码需要指定 version 为 1。");
        }
        catch (Exception error) when (error is SerializationException or System.Xml.XmlException)
        {
            throw new FormatException("JSON 格式或字段类型有误。", error);
        }
    }

    private static T Parse<T>(string? value, T fallback) where T : struct =>
        string.IsNullOrEmpty(value) ? fallback : Enum.TryParse(value, true, out T result) ? result :
            throw new FormatException($"无法识别 {typeof(T).Name} 值 {value}。");

    [DataContract]
    private sealed class Document
    {
        [DataMember(Name = "version", Order = 0)] public int Version { get; set; } = 1;
        [DataMember(Name = "macro", Order = 1, EmitDefaultValue = false)] public Entry? Macro { get; set; }
        [DataMember(Name = "scheme", Order = 2, EmitDefaultValue = false)] public Plan? Scheme { get; set; }
    }

    [DataContract]
    private sealed class Plan
    {
        [DataMember(Name = "name", Order = 0)] public string? Name { get; set; }
        [DataMember(Name = "macros", Order = 1)] public List<Entry>? Macros { get; set; }
    }

    [DataContract]
    private sealed class Entry
    {
        [DataMember(Name = "name", Order = 0)] public string? Name { get; set; }
        [DataMember(Name = "clock", Order = 1, EmitDefaultValue = false)] public ClockData? Clock { get; set; }
        [DataMember(Name = "trigger", Order = 2, EmitDefaultValue = false)] public TriggerData? Trigger { get; set; }
        [DataMember(Name = "steps", Order = 3)] public List<StepData>? Steps { get; set; }
        [DataMember(Name = "favorite", EmitDefaultValue = false)] public bool Favorite { get; set; }

        internal static Entry From(MacroRecipe macro) => new()
        {
            Name = macro.Name,
            Clock = macro.Timing is ClockSettings timing ? new ClockData
            {
                Type = timing.Kind.ToString(), Rate = timing.Rate, CounterFile = timing.CounterPath,
            } : null,
            Trigger = macro.Trigger is MacroTrigger trigger ? new TriggerData
            {
                Type = trigger.Kind.ToString(), Modifiers = trigger.Modifiers == 0 ? null : trigger.Modifiers.ToString(),
                Key = trigger.Key == Keys.None ? null : trigger.Key.ToString(), Seconds = trigger.Seconds,
                MinuteOfDay = trigger.MinuteOfDay, Target = trigger.TargetExe,
            } : null,
            Steps = macro.Steps.Select(StepData.From).ToList(),
            Favorite = macro.Favorite,
        };

        internal MacroRecipe Build()
        {
            var result = new MacroRecipe
            {
                Name = Name?.Trim() ?? "",
                Timing = Clock is ClockData clock ? new ClockSettings
                {
                    Kind = Parse(clock.Type, ClockKind.Milliseconds), Rate = clock.Rate ?? 60,
                    CounterPath = clock.CounterFile,
                } : null,
                Trigger = Trigger is TriggerData trigger ? new MacroTrigger
                {
                    Kind = Parse(trigger.Type, TriggerKind.Manual), Modifiers = Parse<Modifiers>(trigger.Modifiers, 0),
                    Key = Parse(trigger.Key, Keys.None), Seconds = trigger.Seconds ?? 60,
                    MinuteOfDay = trigger.MinuteOfDay ?? 540, TargetExe = trigger.Target,
                } : null,
                Steps = Steps?.Select(step => step?.Build() ?? throw new FormatException("步骤不能为空。")).ToList() ?? [],
                Favorite = Favorite,
            };
            if (result.Validate() is string error)
                throw new FormatException(error);
            return result;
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

        internal static StepData From(MacroStep step) => new()
        {
            Type = step.Kind.ToString(), Text = string.IsNullOrEmpty(step.Text) ? null : step.Text,
            Variable = step.Variable, Model = step.Model, Prompt = step.Prompt,
            Key = step.Kind == ActionKind.Keys ? step.Key.ToString() : null,
            Modifiers = step.Modifiers == 0 ? null : step.Modifiers.ToString(),
            Button = step.Kind == ActionKind.Click ? step.Button.ToString() : null,
            Coordinate = step.Kind == ActionKind.Click ? step.Coordinate.ToString() : null,
            X = step.Kind == ActionKind.Click ? step.X : null,
            Y = step.Kind == ActionKind.Click ? step.Y : null,
            Duration = step.Kind == ActionKind.Wait ? step.Duration : null,
            Repeat = step.Kind == ActionKind.LoopStart ? step.Repetitions : null,
            Executable = step.Executable,
        };

        internal MacroStep Build()
        {
            if (string.IsNullOrWhiteSpace(Type))
                throw new FormatException("每个动作都需要 type。");
            return new MacroStep
            {
                Kind = Parse(Type, ActionKind.Text), Text = Text ?? "", Variable = Variable,
                Model = Model, Prompt = Prompt, Key = Parse(Key, Keys.None),
                Modifiers = Parse<Modifiers>(Modifiers, 0), Button = Parse(Button, ClickButton.Left),
                Coordinate = Parse(Coordinate, ClickCoordinate.Screen),
                X = X ?? 0, Y = Y ?? 0, Units = Duration ?? 0,
                Repetitions = Repeat ?? 0, Executable = Executable,
            };
        }
    }
}
