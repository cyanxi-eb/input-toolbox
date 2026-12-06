using System;
using System.IO;
using System.Security;
using System.Windows.Forms;
using Microsoft.Win32;

namespace KeyboardTyper;

internal readonly struct TriggerBinding(Keys key, Modifiers modifiers = 0, TriggerButton? button = null)
{
    private const string RegistryPath = @"Software\KeyboardTyper";
    private const int MouseMarker = 1 << 28;
    internal Keys Key { get; } = MacroKeys.Normalize(key);
    internal Modifiers Modifiers { get; } = modifiers;
    internal TriggerButton? Button { get; } = button;
    internal TriggerKind Kind => Button.HasValue ? TriggerKind.MouseButton : Modifiers == 0 ? TriggerKind.Key : TriggerKind.Shortcut;
    internal bool IsPulse => TriggerInput.IsPulse(Kind, Key, Button.GetValueOrDefault());
    internal bool IsValid => ToTrigger().IsValid();
    internal bool IsEmergency => Key == Keys.Q && Modifiers == (Modifiers.Ctrl | Modifiers.Alt);

    internal static TriggerBinding From(MacroTrigger trigger) => trigger.Kind == TriggerKind.MouseButton
        ? new(Keys.None, button: trigger.Button) : new(trigger.Key, trigger.Modifiers);

    internal MacroTrigger ToTrigger() => new() { Kind = Kind, Key = Key, Modifiers = Modifiers, Button = Button.GetValueOrDefault() };

    private int RegistryValue => Button.HasValue ? MouseMarker | (int)Button.Value : ((int)Modifiers << 16) | (int)Key;
    internal bool Matches(TriggerBinding other) => RegistryValue == other.RegistryValue;

    public override string ToString() => Button is { } mouse ? TriggerInput.NameOf(mouse) : new Hotkey(Modifiers, Key).ToString();

    internal static TriggerBinding FromRegistryValue(int value) => (value & MouseMarker) != 0
        ? new(Keys.None, button: (TriggerButton)(value & ~MouseMarker))
        : new((Keys)(value & 0xFFFF), (Modifiers)(value >> 16));

    internal static TriggerBinding Load(string setting, Hotkey fallback)
    {
        try
        {
            using var entry = Registry.CurrentUser.OpenSubKey(RegistryPath);
            if (entry?.GetValue(setting) is int value && FromRegistryValue(value) is { IsValid: true, IsEmergency: false } binding)
                return binding;
        }
        catch (Exception error) when (IsSettingsError(error)) { }
        return new TriggerBinding(fallback.Key, fallback.Modifiers);
    }

    internal bool Save(string setting)
    {
        try
        {
            using var entry = Registry.CurrentUser.CreateSubKey(RegistryPath);
            entry.SetValue(setting, RegistryValue, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception error) when (IsSettingsError(error)) { return false; }
    }

    private static bool IsSettingsError(Exception error) => error is IOException or UnauthorizedAccessException or SecurityException;
}
