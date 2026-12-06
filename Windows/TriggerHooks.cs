using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class TriggerHooks : IDisposable
{
    internal const uint KeyboardInjected = 0x10;
    internal const uint MouseInjected = 0x01;
    private const uint KeyboardAltDown = 0x20;
    private const int KeyboardLowLevel = 13;
    private const int MouseLowLevel = 14;

    internal readonly struct TriggerEvent(TriggerKind kind, bool down, Keys key = Keys.None,
        TriggerButton button = TriggerButton.Left, bool modified = false, Modifiers modifiers = 0)
    {
        internal TriggerKind Kind { get; } = kind;
        internal Keys Key { get; } = key;
        internal TriggerButton Button { get; } = button;
        internal bool Down { get; } = down;
        internal bool Modified { get; } = modified || modifiers != 0;
        internal Modifiers Modifiers { get; } = modifiers;
        internal bool IsPulse => TriggerInput.IsPulse(Kind, Key, Button);
        internal (TriggerKind Kind, Keys Key, TriggerButton Button) Binding => (Kind, Key, Button);
    }

    private readonly Func<bool> armed;
    private readonly Func<TriggerEvent, bool> bound;
    private readonly Action<TriggerEvent, bool> fire;
    private readonly Func<TriggerEvent, Point?, bool> intercept;
    private readonly Func<TriggerEvent, Point?, bool>? capture;
    private readonly Action? emergency;
    private readonly HashSet<(TriggerKind, Keys, TriggerButton)> pressed = [];
    private readonly HashSet<(TriggerKind, Keys, TriggerButton)> consumed = [];
    private readonly ConcurrentQueue<TriggerEvent> queue = new();
    private readonly HookProc keyboardProc;
    private readonly HookProc mouseProc;
    private IntPtr keyboard, mouse;

    internal TriggerHooks(Func<bool> armed, Action<TriggerEvent, bool> fire, Func<TriggerEvent, bool>? bound = null,
        Func<TriggerEvent, Point?, bool>? intercept = null, Action? emergency = null,
        Func<TriggerEvent, Point?, bool>? capture = null)
    {
        this.armed = armed;
        this.fire = fire;
        this.bound = bound ?? (_ => true);
        this.intercept = intercept ?? ((_, _) => false);
        this.capture = capture;
        this.emergency = emergency;
        keyboardProc = KeyboardCallback;
        mouseProc = MouseCallback;
    }

    internal bool Install()
    {
        if (keyboard != IntPtr.Zero && mouse != IntPtr.Zero)
            return true;
        IntPtr module = GetModuleHandle(null);
        keyboard = SetWindowsHookEx(KeyboardLowLevel, keyboardProc, module, 0);
        mouse = SetWindowsHookEx(MouseLowLevel, mouseProc, module, 0);
        if (keyboard != IntPtr.Zero && mouse != IntPtr.Zero)
            return true;
        Uninstall();
        return false;
    }

    internal void Drain()
    {
        if (queue.IsEmpty)
            return;
        var events = new List<TriggerEvent>();
        while (queue.TryDequeue(out var input))
            events.Add(input);
        if (events.Count != 0)
            DispatchBatch(events, (input, released) => { if (armed()) fire(input, released); });
    }

    internal static void DispatchBatch(IReadOnlyList<TriggerEvent> events, Action<TriggerEvent, bool> fire)
    {
        var releases = new HashSet<(TriggerKind Kind, Keys Key, TriggerButton Button)>();
        var released = new bool[events.Count];
        for (int i = events.Count - 1; i >= 0; i--)
        {
            var input = events[i];
            var binding = input.Binding;
            if (!input.Down)
                releases.Add(binding);
            else
                released[i] = releases.Contains(binding);
        }
        for (int i = 0; i < events.Count; i++)
            fire(events[i], released[i]);
    }

    internal void Clear()
    {
        while (queue.TryDequeue(out _)) { }
    }

    internal void Uninstall()
    {
        if (keyboard != IntPtr.Zero)
            UnhookWindowsHookEx(keyboard);
        if (mouse != IntPtr.Zero)
            UnhookWindowsHookEx(mouse);
        keyboard = mouse = IntPtr.Zero;
        pressed.Clear();
        consumed.Clear();
        Clear();
    }

    public void Dispose() => Uninstall();

    internal static bool ShouldFire(TriggerKind kind, uint flags) => kind switch
    {
        TriggerKind.Key => (flags & KeyboardInjected) == 0,
        TriggerKind.MouseButton => (flags & MouseInjected) == 0,
        _ => false,
    };

    private static readonly Keys[] ModifierKeys = [Keys.LControlKey, Keys.RControlKey, Keys.LShiftKey,
        Keys.RShiftKey, Keys.LMenu, Keys.RMenu, Keys.LWin, Keys.RWin];

    private bool ConsumedKey(Keys key) => consumed.Contains((TriggerKind.Key, key, TriggerButton.Left));

    private bool HeldKey(Keys key) => ConsumedKey(key) || WindowsInput.IsDown(key);

    private bool ModifiersDown(Keys except = Keys.None)
        => ReadModifiers(except) != 0;

    private Modifiers ReadModifiers(Keys except)
    {
        Modifiers modifiers = 0;
        foreach (var key in ModifierKeys)
            if (key != except && HeldKey(key))
                modifiers |= MacroKeys.ModifierOf(key);
        return modifiers;
    }

    internal static Keys DecodeKey(uint key, uint scan, uint flags) =>
        MacroKeys.FromMessage((Keys)key, (int)(((scan & 0xFF) << 16) | ((flags & 1) << 24)));

    internal bool Receive(TriggerEvent input, Point? point = null, bool alreadyDown = false)
    {
        if (capture is not null)
            return (!input.Down || !alreadyDown || input.IsPulse) && capture(input, point);

        var binding = input.Binding;
        if (!input.Down)
        {
            bool hadDown = pressed.Remove(binding);
            if (!consumed.Remove(binding))
            {
                // Some Print Screen keys only generate an up event.
                if (hadDown || input.Kind != TriggerKind.Key || input.Key != Keys.PrintScreen || !armed() ||
                    !bound(input) || !intercept(input, point) || ModifiersDown())
                    return false;
                queue.Enqueue(new TriggerEvent(TriggerKind.Key, true, input.Key));
            }
            if (armed())
                queue.Enqueue(input);
            return true;
        }
        if (!input.IsPulse && !pressed.Add(binding))
            return consumed.Contains(binding);
        if (alreadyDown && !input.IsPulse)
            return false;

        if (emergency is not null && input.Kind == TriggerKind.Key && input.Key == Keys.Q &&
            (ConsumedKey(Keys.LControlKey) || ConsumedKey(Keys.RControlKey) || ConsumedKey(Keys.LMenu) || ConsumedKey(Keys.RMenu)) &&
            (HeldKey(Keys.LControlKey) || HeldKey(Keys.RControlKey)) && (HeldKey(Keys.LMenu) || HeldKey(Keys.RMenu)))
        {
            consumed.Add(binding);
            emergency();
            return true;
        }
        if (!armed())
            return false;
        // Windows cannot dispatch the registered combination when a modifier was
        // intercepted as a standalone binding. Dispatch the same shortcut here.
        if (input.Kind == TriggerKind.Key && input.Modifiers != 0)
        {
            foreach (var key in ModifierKeys)
                if ((input.Modifiers & MacroKeys.ModifierOf(key)) != 0 && ConsumedKey(key))
                {
                    var shortcut = new TriggerEvent(TriggerKind.Shortcut, true, input.Key, modifiers: input.Modifiers);
                    if (bound(shortcut) && intercept(shortcut, point))
                    {
                        consumed.Add(binding);
                        queue.Enqueue(shortcut);
                        return true;
                    }
                    break;
                }
        }
        if (input.Modified || !bound(input) || !intercept(input, point))
            return false;
        if (!input.IsPulse || input.Kind == TriggerKind.Key)
            consumed.Add(binding);
        queue.Enqueue(input);
        return true;
    }

    private IntPtr KeyboardCallback(int code, IntPtr message, IntPtr data)
    {
        int kind = message.ToInt32();
        if (code == 0 && kind is 0x0100 or 0x0101 or 0x0104 or 0x0105)
        {
            var native = Marshal.PtrToStructure<KeyboardData>(data);
            if (ShouldFire(TriggerKind.Key, native.Flags))
            {
                bool down = kind is 0x0100 or 0x0104;
                var key = DecodeKey(native.Key, native.Scan, native.Flags);
                bool alt = key is not (Keys.LMenu or Keys.RMenu) && (native.Flags & KeyboardAltDown) != 0;
                Modifiers modifiers = down ? ReadModifiers(key) : 0;
                if (down && alt)
                    modifiers |= Modifiers.Alt;
                bool alreadyDown = down && key is not (Keys.Enter or MacroKeys.NumPadEnter) && WindowsInput.IsDown(key);
                if (MacroKeys.IsTriggerKey(key) && Receive(new TriggerEvent(TriggerKind.Key, down, key,
                    modified: modifiers != 0, modifiers: modifiers),
                    alreadyDown: alreadyDown))
                    return new IntPtr(1);
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private IntPtr MouseCallback(int code, IntPtr message, IntPtr data)
    {
        int kind = message.ToInt32();
        if (code == 0 && kind is >= 0x0201 and <= 0x020E)
        {
            var native = Marshal.PtrToStructure<MouseData>(data);
            if (ShouldFire(TriggerKind.MouseButton, native.Flags) && DecodeMouse(kind, native.Data, ModifiersDown()) is { } input &&
                Receive(input, new Point(native.X, native.Y)))
                return new IntPtr(1);
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    internal static TriggerEvent? DecodeMouse(int message, uint data, bool modified = false)
    {
        int detail = unchecked((short)(data >> 16));
        TriggerButton? button = message switch
        {
            0x0201 or 0x0202 => TriggerButton.Left,
            0x0204 or 0x0205 => TriggerButton.Right,
            0x0207 or 0x0208 => TriggerButton.Middle,
            0x020B or 0x020C when detail == 1 => TriggerButton.XButton1,
            0x020B or 0x020C when detail == 2 => TriggerButton.XButton2,
            0x020A when detail != 0 => detail > 0 ? TriggerButton.WheelUp : TriggerButton.WheelDown,
            0x020E when detail != 0 => detail > 0 ? TriggerButton.WheelRight : TriggerButton.WheelLeft,
            _ => null,
        };
        bool down = message is not (0x0202 or 0x0205 or 0x0208 or 0x020C);
        return button is { } found ? new TriggerEvent(TriggerKind.MouseButton, down, button: found, modified: down && modified) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardData
    {
        internal uint Key, Scan, Flags, Time;
        internal UIntPtr Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseData
    {
        internal int X, Y;
        internal uint Data, Flags, Time;
        internal UIntPtr Extra;
    }

    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int id, HookProc callback, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);
}
