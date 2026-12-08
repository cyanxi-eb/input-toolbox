using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace KeyboardTyper;

internal enum ActionKind { Text, Keys, Click, Wait, Launch, LoopStart, LoopEnd, Ai, KeyDown, KeyUp, MouseDown, MouseUp, Move, Wheel, Drag, Parallel }
internal enum TimeUnit { Milliseconds = 0, Clock = 1 }
internal enum ClickButton { Left, Right, Middle, XButton1, XButton2 }
internal enum ClickCoordinate { Screen, TargetWindow, CurrentPosition }
internal enum ClockKind { Milliseconds, Frames, Ticks, CounterFile }
internal enum TriggerKind { Manual, Shortcut, Interval, Daily, Foreground, MouseButton, Key }
internal enum TriggerMode { Press, Hold, Toggle }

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

    [DataMember] internal int Hold { get; set; }
    [DataMember] internal int Repeat { get; set; } = 1;
    [DataMember] internal int Interval { get; set; }
    [DataMember] internal TimeUnit Unit { get; set; }
    [DataMember] internal int Delta { get; set; }
    [DataMember] internal int FromX { get; set; }
    [DataMember] internal int FromY { get; set; }

    [DataMember(EmitDefaultValue = false)] internal List<List<MacroStep>>? Lanes { get; set; }

    [OnDeserializing]
    private void SetDefaults(StreamingContext _) => Repeat = 1;

    internal bool IsPointer => Kind is ActionKind.Click or ActionKind.MouseDown or ActionKind.MouseUp
        or ActionKind.Move or ActionKind.Wheel or ActionKind.Drag;
    internal bool IsKeyAction => Kind is ActionKind.Keys or ActionKind.KeyDown or ActionKind.KeyUp;
    internal bool UsesCurrentPointer => IsPointer && Coordinate == ClickCoordinate.CurrentPosition;
    internal bool IsRepeatable => Kind is ActionKind.Keys or ActionKind.Click;
    internal string UnitLabel(string clockUnit) => Unit == TimeUnit.Clock ? clockUnit : "ms";

    internal int Duration => Units == 0 ? Milliseconds : Units;

    internal const long UnknownDuration = -1;

    internal bool DurationUncertain => Kind is ActionKind.Launch or ActionKind.Ai;

    internal long EstimateMs(ClockSettings? settings)
    {
        long Convert(long value)
        {
            if (value == 0)
                return 0;
            if (Unit != TimeUnit.Clock)
                return value;
            if (settings is null || settings.PerSecond <= 0)
                return UnknownDuration;
            return (long)Math.Round(value * 1000.0 / settings.PerSecond);
        }

        switch (Kind)
        {
            case ActionKind.Wait:
            case ActionKind.Move:
            case ActionKind.Drag:
                return Convert(Duration);
            case ActionKind.Keys:
            case ActionKind.Click:
                return Convert((long)Hold * Repeat + (long)Interval * (Repeat - 1));
            case ActionKind.Launch:
            case ActionKind.Ai:
                return UnknownDuration;
            case ActionKind.Parallel:
                long longest = 0;
                foreach (var lane in Lanes ?? [])
                {
                    long duration = 0;
                    foreach (var step in lane)
                    {
                        if (step.Kind is ActionKind.LoopStart or ActionKind.LoopEnd)
                            return UnknownDuration;
                        long part = step.EstimateMs(settings);
                        if (part < 0)
                            return UnknownDuration;
                        duration += part;
                    }
                    longest = Math.Max(longest, duration);
                }
                return longest;
            default:
                return 0;
        }
    }

    private bool ValidPoint(int x, int y) => Coordinate != ClickCoordinate.TargetWindow || (x >= 0 && y >= 0);

    internal bool IsValid() => Enum.IsDefined(typeof(TimeUnit), Unit) &&
        Enum.IsDefined(typeof(ClickCoordinate), Coordinate) && Enum.IsDefined(typeof(ClickButton), Button) &&
        (!UsesCurrentPointer || Kind is ActionKind.Click or ActionKind.MouseDown or ActionKind.MouseUp) &&
        (IsKeyAction || Enum.IsDefined(typeof(Keys), Key)) && ((uint)Modifiers & ~0xFu) == 0 &&
        (!IsRepeatable || (Hold >= 0 && Repeat is >= 1 and <= 1000 && Interval >= 0)) && Kind switch
    {
        ActionKind.Text => (!string.IsNullOrEmpty(Text) && string.IsNullOrEmpty(Variable)) ||
            (string.IsNullOrEmpty(Text) && IsVariable(Variable)),
        ActionKind.Keys or ActionKind.KeyDown or ActionKind.KeyUp => MacroKeys.IsSupported(Key),
        ActionKind.Click => true,
        ActionKind.MouseDown or ActionKind.MouseUp => ValidPoint(X, Y),
        ActionKind.Wheel => ValidPoint(X, Y) && Delta != 0 && Delta % 120 == 0 && Delta is >= -12000 and <= 12000,
        ActionKind.Move => ValidPoint(X, Y) && Duration is >= 0 and <= 86_400_000,
        ActionKind.Drag => ValidPoint(X, Y) && ValidPoint(FromX, FromY) && (X != FromX || Y != FromY) &&
            Duration is >= 0 and <= 86_400_000,
        ActionKind.Parallel => true,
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
        ActionKind.Keys => Gesture(new Hotkey(Modifiers, Key).ToString()),
        ActionKind.KeyDown or ActionKind.KeyUp => new Hotkey(Modifiers, Key).ToString(),
        ActionKind.MouseDown or ActionKind.MouseUp when UsesCurrentPointer => $"{ButtonName(Button)} · 当前位置",
        ActionKind.MouseDown or ActionKind.MouseUp => $"{ButtonName(Button)} ({X}, {Y})",
        ActionKind.Move => $"移至 ({X}, {Y})",
        ActionKind.Drag => $"({FromX}, {FromY}) → ({X}, {Y})",
        ActionKind.Wheel => $"滚动 {Delta / 120:+#;-#} 格",
        ActionKind.Click when Repeat > 1 || Hold > 0 => Gesture(ButtonName(Button)),
        ActionKind.Click when UsesCurrentPointer => $"{ButtonName(Button)} · 当前位置",
        ActionKind.Click => $"{ButtonName(Button)}  ({X}, {Y})" +
            (Coordinate == ClickCoordinate.TargetWindow ? " · 窗口" : " · 屏幕"),
        ActionKind.Parallel => ParallelSummary(),
        ActionKind.Wait => Duration.ToString(),
        ActionKind.Launch => Path.GetFileName(Executable),
        ActionKind.LoopStart => $"重复 {Repetitions} 次",
        ActionKind.LoopEnd => "返回循环起点",
        _ => $"{Model} → {Variable}",
    };

    private string ParallelSummary()
    {
        long longest = 0;
        foreach (var lane in Lanes ?? [])
        {
            long duration = 0;
            foreach (var step in lane)
            {
                if (step.Kind is ActionKind.LoopStart or ActionKind.LoopEnd)
                    return $"{Lanes!.Count} 轨 · 最长 ?";
                long part = step.EstimateMs(null);
                if (part < 0)
                    return $"{Lanes!.Count} 轨 · 最长 ?";
                duration += part;
            }
            longest = Math.Max(longest, duration);
        }
        return $"{Lanes?.Count ?? 0} 轨 · 最长约 {longest} ms";
    }

    private string Gesture(string name)
    {
        string Time(int value) => Unit == TimeUnit.Clock ? $"{value} 时钟单位" :
            value >= 1000 ? $"{value / 1000.0:0.###}s" : $"{value}ms";
        string gesture = Hold > 0 ? $"按住 {name} {Time(Hold)}" : name;
        return Repeat == 1 ? gesture : $"{gesture} ×{Repeat} {Time(Interval)}";
    }

    internal static string ButtonName(ClickButton button) => button switch
    {
        ClickButton.Left => "左键",
        ClickButton.Right => "右键",
        ClickButton.XButton1 => "侧键 1",
        ClickButton.XButton2 => "侧键 2",
        _ => "中键",
    };
}

internal sealed class MacroFormatException(string message) : SerializationException(message);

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

    [DataMember] internal int Version { get; private set; } = 2;
    [DataMember] internal bool LockTarget { get; set; }

    // An absent value enables legacy recipes. A nullable Boolean also persists explicit false.
    [DataMember(Name = "Enabled", EmitDefaultValue = false)] private bool? enabled;
    internal bool Enabled
    {
        get => enabled != false;
        set => enabled = value ? null : false;
    }

    [OnDeserialized]
    private void Upgrade(StreamingContext _)
    {
        if (Version is < 0 or > 2)
            throw new MacroFormatException("宏版本不受支持。");
        if (Steps != null && ValidateSteps(Steps, legacy: Version < 2) is string error)
            throw new MacroFormatException(error);
        if (Version < 2)
            LockTarget = true;
        Version = 2;
    }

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

        return ValidateSteps(Steps);
    }

    private static string? ValidateSteps(IReadOnlyList<MacroStep> steps, string prefix = "", bool legacy = false)
    {
        int depth = 0;
        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            string position = $"{prefix}第 {i + 1} 步";
            if (step is null || !Enum.IsDefined(typeof(ActionKind), step.Kind))
                return $"{position}的动作类型未知。";
            if (prefix.Length != 0 && step.Kind is (ActionKind.Launch or ActionKind.Ai))
                return $"{position}不能使用打开应用或 AI 文本。";
            if (legacy)
                step.Unit = step.Units == 0 ? TimeUnit.Milliseconds : TimeUnit.Clock;
            if (!step.IsValid())
                return $"{position}的参数无效。";
            if (step.Kind == ActionKind.Parallel)
            {
                if (prefix.Length != 0)
                    return $"{position}不能再嵌套并行组。";
                if (step.Lanes is not { Count: >= 2 and <= 8 } lanes)
                    return $"{position}的并行组需要 2–8 条轨。";
                for (int j = 0; j < lanes.Count; j++)
                {
                    string lanePosition = $"{position}的并行组，第 {j + 1} 轨";
                    if (lanes[j] is not { Count: >= 1 and <= 200 } lane)
                        return $"{lanePosition}需要 1–200 个动作。";
                    if (ValidateSteps(lane, lanePosition + "，", legacy) is string error)
                        return error;
                }
            }
            if (step.Kind == ActionKind.LoopStart && ++depth > 32)
                return $"{position}超过循环嵌套上限（32 层）。";
            if (step.Kind == ActionKind.LoopEnd && i > 0 && steps[i - 1].Kind == ActionKind.LoopStart)
                return $"{prefix}第 {i} 步的循环至少需要一个动作。";
            if (step.Kind == ActionKind.LoopEnd && --depth < 0)
                return $"{position}缺少对应的循环开始。";
        }
        return depth == 0 ? null : $"{prefix}有循环缺少结束动作。";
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

    internal double ToMilliseconds(int value, TimeUnit unit) =>
        unit == TimeUnit.Milliseconds ? value : value * 1000.0 / PerSecond;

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
    [DataMember(EmitDefaultValue = false)] internal TriggerButton Button { get; set; }
    [DataMember(EmitDefaultValue = false)] internal TriggerMode Mode { get; set; }
    [DataMember(EmitDefaultValue = false)] internal bool GShift { get; set; }

    internal bool IsInputBinding => Kind is TriggerKind.Key or TriggerKind.MouseButton;
    internal bool UsesBinding => IsInputBinding || Kind == TriggerKind.Shortcut;

    internal bool IsValid() => (!GShift || IsInputBinding) && Kind switch
    {
        TriggerKind.Manual => true,
        TriggerKind.Shortcut => Modifiers != 0 && ((uint)Modifiers & ~0xFu) == 0 &&
            MacroKeys.ShortcutKeys.Contains(Key),
        TriggerKind.Interval => Seconds is >= 1 and <= 86400 && IsExeName(TargetExe),
        TriggerKind.Daily => MinuteOfDay is >= 0 and < 1440 && IsExeName(TargetExe),
        TriggerKind.Foreground => IsExeName(TargetExe),
        TriggerKind.Key => ValidRawTrigger() && MacroKeys.IsTriggerKey(Key),
        TriggerKind.MouseButton => ValidRawTrigger() && Enum.IsDefined(typeof(TriggerButton), Button),
        _ => false,
    };

    internal bool IsValidGShiftKey() => IsInputBinding && !GShift && !TriggerInput.IsPulse(Kind, Key, Button) && IsValid();

    private bool ValidRawTrigger() => Modifiers == 0 && Enum.IsDefined(typeof(TriggerMode), Mode) &&
        (!TriggerInput.IsPulse(Kind, Key, Button) || Mode == TriggerMode.Press) &&
        (string.IsNullOrEmpty(TargetExe) || IsExeName(TargetExe));

    internal static string? ValidateTriggers(IEnumerable<MacroRecipe> macros, MacroTrigger? gShiftTrigger = null)
    {
        var list = macros as IReadOnlyList<MacroRecipe> ?? macros.ToList();
        if (gShiftTrigger is { IsInputBinding: true } shift)
        {
            var shiftBinding = TriggerBinding.From(shift);
            foreach (var macro in list)
            {
                if (!macro.Enabled || macro.Trigger is not { IsInputBinding: true } trig)
                    continue;
                if (TriggerBinding.From(trig).Matches(shiftBinding))
                    return $"「{macro.Name}」的触发键与 G-Shift 切换键（{shiftBinding}）冲突。";
            }
        }
        foreach (var (first, duplicate) in TriggerConflicts(list))
        {
            var trigger = duplicate.Trigger!;
            string layer = trigger.GShift ? "G-Shift 层 " : "";
            string name = trigger.Kind switch
            {
                TriggerKind.Shortcut => $"快捷键 {new Hotkey(trigger.Modifiers, trigger.Key)}",
                TriggerKind.Key => $"{layer}键 {Hotkey.KeyName(trigger.Key)}",
                _ => $"{layer}{TriggerInput.NameOf(trigger.Button)}",
            };
            return $"「{first.Name}」和「{duplicate.Name}」绑定了同一个{name}。";
        }
        return null;
    }

    internal static IEnumerable<(MacroRecipe First, MacroRecipe Duplicate)> TriggerConflicts(IEnumerable<MacroRecipe> macros)
    {
        var seen = new Dictionary<(TriggerKind Kind, Modifiers Modifiers, int Code, bool GShift), MacroRecipe>();
        foreach (var macro in macros)
        {
            if (!macro.Enabled || macro.Trigger is not { } trigger)
                continue;
            var kind = trigger.Kind;
            if (kind is not (TriggerKind.Shortcut or TriggerKind.Key or TriggerKind.MouseButton))
                continue;
            var binding = (kind, kind == TriggerKind.Shortcut ? trigger.Modifiers : 0,
                kind == TriggerKind.MouseButton ? (int)trigger.Button : (int)MacroKeys.Normalize(trigger.Key),
                trigger.IsInputBinding && trigger.GShift);
            if (!seen.TryGetValue(binding, out var first))
            {
                seen.Add(binding, macro);
                continue;
            }
            yield return (first, macro);
        }
    }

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
    [DataMember(EmitDefaultValue = false)] internal MacroTrigger? GShiftTrigger { get; set; }
    public override string ToString() => Name;

    internal bool IsValid() => Id != Guid.Empty && !string.IsNullOrWhiteSpace(Name) && Name.Length <= 100 &&
        Macros is { Count: <= 1000 } && Macros.All(macro => macro is not null && macro.Validate() is null) &&
        Macros.Select(macro => macro.Id).Distinct().Count() == Macros.Count &&
        (GShiftTrigger is null || GShiftTrigger.IsValidGShiftKey());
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
