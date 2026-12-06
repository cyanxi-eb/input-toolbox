using System;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper;

internal static class MacroKeys
{
    // Windows uses VK_RETURN for both Enter keys. Keep a separate identity for
    // the extended key in stored macros and translate it back when injecting.
    internal const Keys NumPadEnter = (Keys)(0x100 | (int)Keys.Enter);

    internal static readonly (string Name, Keys[] Keys)[] Groups =
    [
        ("字母与数字", [.. Range(Keys.A, 26), .. Range(Keys.D0, 10)]),
        ("修饰键与锁定键", [Keys.LControlKey, Keys.RControlKey, Keys.LShiftKey, Keys.RShiftKey,
            Keys.LMenu, Keys.RMenu, Keys.LWin, Keys.RWin, Keys.Capital, Keys.NumLock, Keys.Scroll]),
        ("编辑与导航", [Keys.Enter, Keys.Tab, Keys.Space, Keys.Back, Keys.Escape,
            Keys.Insert, Keys.Delete, Keys.Home, Keys.End, Keys.PageUp, Keys.PageDown,
            Keys.Left, Keys.Up, Keys.Right, Keys.Down, Keys.Apps]),
        ("数字小键盘", [.. Range(Keys.NumPad0, 10), Keys.Decimal,
            Keys.Add, Keys.Subtract, Keys.Multiply, Keys.Divide, NumPadEnter, Keys.Separator]),
        ("功能与系统键", [.. Range(Keys.F1, 24), Keys.PrintScreen, Keys.Pause, Keys.Cancel, Keys.Sleep,
            Keys.Help, Keys.Select, Keys.Execute, Keys.Clear]),
        ("标点与输入法", [Keys.Oem3, Keys.OemMinus, Keys.Oemplus, Keys.OemOpenBrackets,
            Keys.OemCloseBrackets, Keys.Oem5, Keys.Oem1, Keys.Oem7, Keys.Oemcomma, Keys.OemPeriod,
            Keys.OemQuestion, Keys.OemBackslash, Keys.Oem8, Keys.KanaMode, Keys.JunjaMode, Keys.FinalMode,
            Keys.HanjaMode, Keys.IMEConvert, Keys.IMENonconvert, Keys.IMEAccept, Keys.IMEModeChange]),
        ("媒体与浏览器", [Keys.VolumeMute, Keys.VolumeDown, Keys.VolumeUp, Keys.MediaNextTrack,
            Keys.MediaPreviousTrack, Keys.MediaStop, Keys.MediaPlayPause, Keys.BrowserBack, Keys.BrowserForward,
            Keys.BrowserRefresh, Keys.BrowserStop, Keys.BrowserSearch, Keys.BrowserFavorites, Keys.BrowserHome,
            Keys.LaunchMail, Keys.SelectMedia, Keys.LaunchApplication1, Keys.LaunchApplication2]),
    ];

    internal static bool IsSupported(Keys key) => Groups.Any(group => Array.IndexOf(group.Keys, Normalize(key)) >= 0);

    internal static readonly Keys[] ShortcutKeys = Groups.SelectMany(group => group.Keys)
        .Where(key => key != NumPadEnter && !IsModifier(key)).ToArray();

    // Low-level keyboard hooks can report OEM virtual keys absent from WinForms' Keys enum.
    internal static bool IsTriggerKey(Keys key) => key == NumPadEnter ||
        (int)key is >= 0x08 and <= 0xFE && key is not (Keys.ProcessKey or Keys.Packet);

    internal static Keys Normalize(Keys key) => key switch
    {
        Keys.ControlKey => Keys.LControlKey,
        Keys.ShiftKey => Keys.LShiftKey,
        Keys.Menu => Keys.LMenu,
        _ => key,
    };

    internal static bool IsModifier(Keys key) => Normalize(key) is Keys.LControlKey or Keys.RControlKey
        or Keys.LShiftKey or Keys.RShiftKey or Keys.LMenu or Keys.RMenu or Keys.LWin or Keys.RWin;

    internal static Modifiers ModifierOf(Keys key) => Normalize(key) switch
    {
        Keys.LControlKey or Keys.RControlKey => Modifiers.Ctrl,
        Keys.LShiftKey or Keys.RShiftKey => Modifiers.Shift,
        Keys.LMenu or Keys.RMenu => Modifiers.Alt,
        Keys.LWin or Keys.RWin => Modifiers.Win,
        _ => 0,
    };

    internal static Keys FromMessage(Keys key, int flags)
    {
        bool extended = (flags & 0x01000000) != 0;
        int scan = (flags >> 16) & 0xFF;
        return key switch
        {
            Keys.ControlKey => extended ? Keys.RControlKey : Keys.LControlKey,
            Keys.Menu => extended ? Keys.RMenu : Keys.LMenu,
            Keys.ShiftKey => scan == 0x36 ? Keys.RShiftKey : Keys.LShiftKey,
            Keys.Enter when extended => NumPadEnter,
            Keys.Insert when !extended && scan == 0x52 => Keys.NumPad0,
            Keys.End when !extended && scan == 0x4F => Keys.NumPad1,
            Keys.Down when !extended && scan == 0x50 => Keys.NumPad2,
            Keys.PageDown when !extended && scan == 0x51 => Keys.NumPad3,
            Keys.Left when !extended && scan == 0x4B => Keys.NumPad4,
            Keys.Clear when !extended && scan == 0x4C => Keys.NumPad5,
            Keys.Right when !extended && scan == 0x4D => Keys.NumPad6,
            Keys.Home when !extended && scan == 0x47 => Keys.NumPad7,
            Keys.Up when !extended && scan == 0x48 => Keys.NumPad8,
            Keys.PageUp when !extended && scan == 0x49 => Keys.NumPad9,
            Keys.Delete when !extended && scan == 0x53 => Keys.Decimal,
            _ => key,
        };
    }

    internal static string CodeName(Keys key) => key == NumPadEnter ? nameof(NumPadEnter) : key.ToString();

    private static Keys[] Range(Keys first, int count) => Enumerable.Range((int)first, count)
        .Select(value => (Keys)value).ToArray();
}
