using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Windows.Forms;

namespace KeyboardTyper;

internal enum ActionKind { Text, Keys, Click, Wait }
internal enum ClickButton { Left, Right, Middle }

[DataContract]
internal sealed class MacroStep
{
    [DataMember] internal ActionKind Kind { get; set; }
    [DataMember] internal string Text { get; set; } = "";
    [DataMember] internal Modifiers Modifiers { get; set; }
    [DataMember] internal Keys Key { get; set; }
    [DataMember] internal ClickButton Button { get; set; }
    [DataMember] internal int X { get; set; }
    [DataMember] internal int Y { get; set; }
    [DataMember] internal int Milliseconds { get; set; }

    internal static readonly Keys[] PlaybackKeys =
    [
        ..Hotkey.AvailableKeys, Keys.Enter, Keys.Tab, Keys.Space, Keys.Back, Keys.Delete,
        Keys.Insert, Keys.Home, Keys.End, Keys.PageUp, Keys.PageDown,
        Keys.Up, Keys.Down, Keys.Left, Keys.Right
    ];

    internal bool IsValid() => Kind switch
    {
        ActionKind.Text => !string.IsNullOrEmpty(Text),
        ActionKind.Keys => ((uint)Modifiers & ~0xFu) == 0 && Array.IndexOf(PlaybackKeys, Key) >= 0,
        ActionKind.Click => Enum.IsDefined(typeof(ClickButton), Button),
        ActionKind.Wait => Milliseconds is >= 50 and <= 60000,
        _ => false,
    };

    internal string TypeName => Kind switch
    {
        ActionKind.Text => "键盘文字",
        ActionKind.Keys => "按键组合",
        ActionKind.Click => "鼠标点击",
        _ => "等待",
    };

    internal string Description => Kind switch
    {
        ActionKind.Text => $"已隐藏 · {Text.Length} 个字符单位",
        ActionKind.Keys => new Hotkey(Modifiers, Key).ToString(),
        ActionKind.Click => $"{ButtonName(Button)}  ({X}, {Y})",
        _ => $"{Milliseconds} ms",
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
    public override string ToString() => Name;
}

internal readonly struct InputTarget(IntPtr window, uint process)
{
    internal IntPtr Window { get; } = window;
    internal uint Process { get; } = process;
}
