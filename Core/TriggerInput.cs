using System.Windows.Forms;

namespace KeyboardTyper;

internal enum TriggerButton
{
    Left, Right, Middle, XButton1, XButton2, WheelUp, WheelDown, WheelLeft, WheelRight,
    G502G6, G502G7, G502G8, G502G9, G502TiltRight, G502TiltLeft,
}

internal static class TriggerInput
{
    internal static string NameOf(TriggerButton button) => button switch
    {
        TriggerButton.Left => "鼠标左键",
        TriggerButton.Right => "鼠标右键",
        TriggerButton.Middle => "鼠标中键",
        TriggerButton.XButton1 => "鼠标侧键 1（后退）",
        TriggerButton.XButton2 => "鼠标侧键 2（前进）",
        TriggerButton.WheelUp => "滚轮向上",
        TriggerButton.WheelDown => "滚轮向下",
        TriggerButton.WheelLeft => "滚轮向左",
        TriggerButton.WheelRight => "滚轮向右",
        TriggerButton.G502G6 => "G502 · G6（DPI 切换）",
        TriggerButton.G502G7 => "G502 · G7（DPI −）",
        TriggerButton.G502G8 => "G502 · G8（DPI ＋）",
        TriggerButton.G502G9 => "G502 · G9（切换方案）",
        TriggerButton.G502TiltRight => "G502 · 滚轮右拨",
        TriggerButton.G502TiltLeft => "G502 · 滚轮左拨",
        _ => button.ToString(),
    };

    internal static bool IsPulse(TriggerKind kind, Keys key, TriggerButton button) =>
        kind == TriggerKind.Key && key == Keys.Pause || kind == TriggerKind.MouseButton &&
        button is TriggerButton.WheelUp or TriggerButton.WheelDown or TriggerButton.WheelLeft or TriggerButton.WheelRight;

    internal const int FirstG502Slot = 5;
    internal const int G502SlotCount = 11;
    internal const int G502Mask = 0x07E0;

    internal static bool IsG502(TriggerButton button) => button is >= TriggerButton.G502G6 and <= TriggerButton.G502TiltLeft;

    internal static int G502Slot(TriggerButton button) => FirstG502Slot + (button - TriggerButton.G502G6);

    internal static TriggerButton FromG502Slot(int slot) => TriggerButton.G502G6 + (slot - FirstG502Slot);
}
