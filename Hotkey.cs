using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Windows.Forms;
using Microsoft.Win32;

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
    private const string SettingsPath = @"Software\KeyboardTyper";
    internal static readonly Hotkey Default = new(Modifiers.Ctrl | Modifiers.Alt, Keys.F8);
    internal static readonly Hotkey MacroDefault = new(Modifiers.Ctrl | Modifiers.Alt, Keys.F9);

    internal static readonly Keys[] AvailableKeys = Enumerable.Range((int)Keys.A, 26)
        .Concat(Enumerable.Range((int)Keys.D0, 10))
        .Concat(Enumerable.Range((int)Keys.F1, 24))
        .Select(value => (Keys)value)
        .ToArray();

    internal readonly Modifiers Modifiers;
    internal readonly Keys Key;
    private int SettingValue => ((int)Modifiers << 16) | (int)Key;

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
            Keys.Back => "Backspace",
            Keys.PageUp => "Page Up",
            Keys.PageDown => "Page Down",
            _ => key.ToString(),
        };

    public override string ToString()
    {
        var modifiers = Modifiers;
        var orderedModifiers = new[] { Modifiers.Ctrl, Modifiers.Alt, Modifiers.Shift, Modifiers.Win };
        return string.Join(" + ", orderedModifiers.Where(modifier => modifiers.HasFlag(modifier))
            .Select(modifier => modifier.ToString()).Concat(new[] { KeyName(Key) }));
    }

    internal bool Matches(Hotkey other) => SettingValue == other.SettingValue;

    internal static Hotkey Load(string settingName, Hotkey fallback)
    {
        try
        {
            using var settings = Registry.CurrentUser.OpenSubKey(SettingsPath);
            if (settings?.GetValue(settingName) is int value)
            {
                var modifiers = (Modifiers)(value >> 16);
                var key = (Keys)(value & 0xFFFF);
                if (modifiers != 0 && ((uint)modifiers & ~0xFu) == 0 && AvailableKeys.Contains(key))
                    return new Hotkey(modifiers, key);
            }
        }
        catch (Exception ex) when (IsSettingsError(ex)) { }

        return fallback;
    }

    internal bool TrySave(string settingName)
    {
        try
        {
            using var settings = Registry.CurrentUser.CreateSubKey(SettingsPath);
            settings.SetValue(settingName, SettingValue, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception ex) when (IsSettingsError(ex))
        {
            return false;
        }
    }

    private static bool IsSettingsError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or SecurityException;
}
