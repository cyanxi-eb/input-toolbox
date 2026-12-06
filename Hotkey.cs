using System;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper;

[Flags]
internal enum Modifiers : uint
{
    Alt = 1,
    Ctrl = 2,
    Shift = 4,
    Win = 8,
}

internal readonly struct Hotkey
{
    internal static readonly Hotkey Default = new(Modifiers.Ctrl | Modifiers.Alt, Keys.F8);
    internal static readonly Hotkey MacroDefault = new(Modifiers.Ctrl | Modifiers.Alt, Keys.F9);

    internal readonly Modifiers Modifiers;
    internal readonly Keys Key;

    internal Hotkey(Modifiers modifiers, Keys key)
    {
        Modifiers = modifiers;
        Key = key;
    }

    internal static string KeyName(Keys key) => key >= Keys.D0 && key <= Keys.D9
        ? ((char)key).ToString()
        : key switch
        {
            Keys.Enter => "Enter",
            MacroKeys.NumPadEnter => "小键盘 Enter",
            Keys.Back => "Backspace",
            Keys.PageUp => "Page Up",
            Keys.PageDown => "Page Down",
            Keys.Escape => "Esc",
            Keys.ControlKey or Keys.LControlKey => "左 Ctrl",
            Keys.RControlKey => "右 Ctrl",
            Keys.ShiftKey or Keys.LShiftKey => "左 Shift",
            Keys.RShiftKey => "右 Shift",
            Keys.Menu or Keys.LMenu => "左 Alt",
            Keys.RMenu => "右 Alt",
            Keys.LWin => "左 Win",
            Keys.RWin => "右 Win",
            Keys.Capital => "Caps Lock",
            Keys.NumLock => "Num Lock",
            Keys.Scroll => "Scroll Lock",
            Keys.PrintScreen => "Print Screen",
            Keys.Apps => "菜单键",
            >= Keys.NumPad0 and <= Keys.NumPad9 => $"小键盘 {key - Keys.NumPad0}",
            Keys.Decimal => "小键盘 .",
            Keys.Add => "小键盘 +",
            Keys.Subtract => "小键盘 -",
            Keys.Multiply => "小键盘 *",
            Keys.Divide => "小键盘 /",
            Keys.Separator => "小键盘分隔符",
            Keys.Oem3 => "` ~ (OEM 3)",
            Keys.OemMinus => "- _ (OEM Minus)",
            Keys.Oemplus => "= + (OEM Plus)",
            Keys.OemOpenBrackets => "[ { (OEM 4)",
            Keys.OemCloseBrackets => "] } (OEM 6)",
            Keys.Oem5 => "\\ | (OEM 5)",
            Keys.Oem1 => "; : (OEM 1)",
            Keys.Oem7 => "' \" (OEM 7)",
            Keys.Oemcomma => ", < (OEM Comma)",
            Keys.OemPeriod => ". > (OEM Period)",
            Keys.OemQuestion => "/ ? (OEM 2)",
            Keys.OemBackslash => "ISO 标点键 (OEM 102)",
            _ => key.ToString(),
        };

    public override string ToString()
    {
        var modifiers = Modifiers;
        var orderedModifiers = new[] { Modifiers.Ctrl, Modifiers.Alt, Modifiers.Shift, Modifiers.Win };
        return string.Join(" + ", orderedModifiers.Where(modifier => modifiers.HasFlag(modifier))
            .Select(modifier => modifier.ToString()).Concat(new[] { KeyName(Key) }));
    }

}
