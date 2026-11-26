using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace KeyboardTyper;

internal enum ActionKind { Text, Keys, Click, Wait, Launch, LoopStart, LoopEnd, Ai }
internal enum ClickButton { Left, Right, Middle }
internal enum ClickCoordinate { Screen, TargetWindow }
internal enum ClockKind { Milliseconds, Frames, Ticks, CounterFile }
internal enum TriggerKind { Manual, Shortcut, Interval, Daily, Foreground }

[DataContract]
internal sealed class MacroStep
{
    [DataMember] internal ActionKind Kind { get; set; }
    [DataMember] internal string Text { get; set; } = "";
    [DataMember] internal Modifiers Modifiers { get; set; }
    [DataMember] internal Keys Key { get; set; }
    [DataMember] internal ClickButton Button { get; set; }
    [DataMember] internal ClickCoordinate Coordinate { get; set; }
    [DataMember] internal int X { get; set; }
    [DataMember] internal int Y { get; set; }
    [DataMember] internal int Milliseconds { get; set; }
    [DataMember] internal int Units { get; set; }
    [DataMember] internal int Repetitions { get; set; }
    [DataMember] internal string? Executable { get; set; }
    [DataMember] internal string? Variable { get; set; }
    [DataMember] internal string? Model { get; set; }
    [DataMember] internal string? Prompt { get; set; }

    internal int Duration => Units == 0 ? Milliseconds : Units;

    internal static readonly Keys[] PlaybackKeys =
    [
        ..Hotkey.AvailableKeys, Keys.Enter, Keys.Tab, Keys.Space, Keys.Back, Keys.Delete,
        Keys.Insert, Keys.Home, Keys.End, Keys.PageUp, Keys.PageDown,
        Keys.Up, Keys.Down, Keys.Left, Keys.Right
    ];

    internal bool IsValid() => Kind switch
    {
        ActionKind.Text => (!string.IsNullOrEmpty(Text) && string.IsNullOrEmpty(Variable)) ||
            (string.IsNullOrEmpty(Text) && IsVariable(Variable)),
        ActionKind.Keys => ((uint)Modifiers & ~0xFu) == 0 && Array.IndexOf(PlaybackKeys, Key) >= 0,
        ActionKind.Click => Enum.IsDefined(typeof(ClickButton), Button) &&
            Enum.IsDefined(typeof(ClickCoordinate), Coordinate),
        ActionKind.Wait => Duration is >= 1 and <= 86_400_000,
        ActionKind.Launch => IsLocalPath(Executable) && Executable!.EndsWith(".exe", StringComparison.OrdinalIgnoreCase),
        ActionKind.LoopStart => Repetitions is >= 2 and <= 100000,
        ActionKind.LoopEnd => true,
        ActionKind.Ai => IsVariable(Variable) && Model is { Length: > 0 and <= 128 } && !string.IsNullOrWhiteSpace(Model) &&
            !string.IsNullOrWhiteSpace(Prompt) && Prompt!.Length <= 16000,
        _ => false,
    };

    internal static bool IsVariable(string? name) => name is not null &&
        Regex.IsMatch(name, @"\A[A-Za-z_][A-Za-z0-9_]{0,39}\z");

    internal static bool IsLocalPath(string? path) => path is { Length: >= 4 } &&
        char.IsLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/') &&
        path.IndexOfAny(Path.GetInvalidPathChars()) == -1;

    internal string TypeName => NameOf(Kind);

    internal static string NameOf(ActionKind kind) => ActionCatalog.NameOf(kind);

    internal string Description => Kind switch
    {
        ActionKind.Text => string.IsNullOrEmpty(Variable) ? $"已隐藏 · {Text?.Length ?? 0} 个字符" : $"变量 {Variable}",
        ActionKind.Keys => new Hotkey(Modifiers, Key).ToString(),
        ActionKind.Click => $"{ButtonName(Button)}  ({X}, {Y})" +
            (Coordinate == ClickCoordinate.TargetWindow ? " · 窗口" : " · 屏幕"),
        ActionKind.Wait => Duration.ToString(),
        ActionKind.Launch => Path.GetFileName(Executable),
        ActionKind.LoopStart => $"重复 {Repetitions} 次",
        ActionKind.LoopEnd => "返回循环起点",
        _ => $"{Model} → {Variable}",
    };

    internal static string ButtonName(ClickButton button) => button switch
    {
        ClickButton.Left => "左键",
        ClickButton.Right => "右键",
        _ => "中键",
    };
}

[DataContract]
internal sealed class MacroRecipe
{
    [DataMember] internal Guid Id { get; set; } = Guid.NewGuid();
    [DataMember] internal string Name { get; set; } = "";
    [DataMember] internal List<MacroStep> Steps { get; set; } = [];
    [DataMember] internal ClockSettings? Timing { get; set; }
    [DataMember] internal MacroTrigger? Trigger { get; set; }
    [DataMember(EmitDefaultValue = false)] internal bool AllowProgram { get; set; }
    [DataMember(EmitDefaultValue = false)] internal bool Favorite { get; set; }

    public override string ToString() => Name;

    internal string? Validate()
    {
        if (Id == Guid.Empty || string.IsNullOrWhiteSpace(Name) || Name.Length > 100)
            return "请输入 1–100 个字符的宏名称。";
        if (Steps is null || Steps.Count is < 1 or > 10000)
            return "宏必须包含 1–10000 个动作。";
        if (Timing is not null && !Timing.IsValid())
            return "时钟设置无效。";
        if (Trigger is not null && !Trigger.IsValid())
            return "触发设置无效。";

        int depth = 0;
        for (int i = 0; i < Steps.Count; i++)
        {
            var step = Steps[i];
            if (step is null || !step.IsValid())
                return $"第 {i + 1} 步的参数无效。";
            if (step.Kind == ActionKind.LoopStart && ++depth > 32)
                return "循环最多嵌套 32 层。";
            if (step.Kind == ActionKind.LoopEnd && i > 0 && Steps[i - 1].Kind == ActionKind.LoopStart)
                return $"第 {i} 步的循环至少需要一个动作。";
            if (step.Kind == ActionKind.LoopEnd && --depth < 0)
                return $"第 {i + 1} 步缺少对应的循环开始。";
        }
        return depth == 0 ? null : "有循环缺少结束动作。";
    }
}

[DataContract]
internal sealed class ClockSettings
{
    [DataMember] internal ClockKind Kind { get; set; }
    [DataMember] internal double Rate { get; set; } = 60;
    [DataMember] internal string? CounterPath { get; set; }

    internal bool IsValid() => Kind switch
    {
        ClockKind.Milliseconds => true,
        ClockKind.Frames or ClockKind.Ticks => Rate is >= 0.01 and <= 100000,
        ClockKind.CounterFile => MacroStep.IsLocalPath(CounterPath),
        _ => false,
    };

    internal string Unit => Kind switch
    {
        ClockKind.Frames => "帧",
        ClockKind.Ticks or ClockKind.CounterFile => "ticks",
        _ => "ms",
    };

    internal double PerSecond => Kind == ClockKind.Milliseconds ? 1000 : Rate;
}

[DataContract]
internal sealed class MacroTrigger
{
    [DataMember] internal TriggerKind Kind { get; set; }
    [DataMember] internal Modifiers Modifiers { get; set; }
    [DataMember] internal Keys Key { get; set; }
    [DataMember] internal int Seconds { get; set; } = 60;
    [DataMember] internal int MinuteOfDay { get; set; } = 540;
    [DataMember] internal string? TargetExe { get; set; }

    internal bool IsValid() => Kind switch
    {
        TriggerKind.Manual => true,
        TriggerKind.Shortcut => Modifiers != 0 && ((uint)Modifiers & ~0xFu) == 0 &&
            Hotkey.AvailableKeys.Contains(Key),
        TriggerKind.Interval => Seconds is >= 1 and <= 86400 && IsExeName(TargetExe),
        TriggerKind.Daily => MinuteOfDay is >= 0 and < 1440 && IsExeName(TargetExe),
        TriggerKind.Foreground => IsExeName(TargetExe),
        _ => false,
    };

    private static bool IsExeName(string? value) => value is { Length: >= 5 and <= 100 } &&
        value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
}

[DataContract]
internal sealed class MacroScheme
{
    [DataMember] internal Guid Id { get; set; } = Guid.NewGuid();
    [DataMember] internal string Name { get; set; } = "默认方案";
    [DataMember] internal List<MacroRecipe> Macros { get; set; } = [];
    public override string ToString() => Name;

    internal bool IsValid() => Id != Guid.Empty && !string.IsNullOrWhiteSpace(Name) && Name.Length <= 100 &&
        Macros is { Count: <= 1000 } && Macros.All(macro => macro is not null && macro.Validate() is null) &&
        Macros.Select(macro => macro.Id).Distinct().Count() == Macros.Count;
}

[DataContract]
internal sealed class MacroWorkspace
{
    [DataMember] internal Guid ActiveScheme { get; set; }
    [DataMember] internal List<MacroScheme> Schemes { get; set; } = [];

    internal static MacroWorkspace Create(List<MacroRecipe>? legacy = null)
    {
        var scheme = new MacroScheme { Macros = legacy ?? [] };
        return new MacroWorkspace { ActiveScheme = scheme.Id, Schemes = [scheme] };
    }

    internal bool IsValid() => Schemes is { Count: >= 1 and <= 1000 } &&
        Schemes.All(scheme => scheme is not null && scheme.IsValid()) &&
        Schemes.Select(scheme => scheme.Id).Distinct().Count() == Schemes.Count &&
        Schemes.Any(scheme => scheme.Id == ActiveScheme);
}

internal readonly struct InputTarget(IntPtr window, uint process)
{
    internal IntPtr Window { get; } = window;
    internal uint Process { get; } = process;
}
