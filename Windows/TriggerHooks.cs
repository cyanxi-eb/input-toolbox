using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
        ClickButton button = ClickButton.Left, bool modified = false)
    {
        internal TriggerKind Kind { get; } = kind;
        internal Keys Key { get; } = key;
        internal ClickButton Button { get; } = button;
        internal bool Down { get; } = down;
        internal bool Modified { get; } = modified;
    }

    private readonly Func<bool> armed;
    private readonly Func<TriggerEvent, bool> bound;
    private readonly Action<TriggerEvent, bool> fire;
    private readonly ConcurrentQueue<TriggerEvent> queue = new();
    private readonly HookProc keyboardProc;
    private readonly HookProc mouseProc;
    private IntPtr keyboard, mouse;

    internal TriggerHooks(Func<bool> armed, Action<TriggerEvent, bool> fire, Func<TriggerEvent, bool>? bound = null)
    {
        this.armed = armed;
        this.fire = fire;
        this.bound = bound ?? (_ => true);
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
        var events = new List<TriggerEvent>();
        while (queue.TryDequeue(out var input))
            events.Add(input);
        if (events.Count != 0)
            DispatchBatch(events, (input, released) => { if (armed()) fire(input, released); });
    }

    internal static void DispatchBatch(IReadOnlyList<TriggerEvent> events, Action<TriggerEvent, bool> fire)
    {
        var releases = new HashSet<(TriggerKind Kind, Keys Key, ClickButton Button)>();
        var released = new bool[events.Count];
        for (int i = events.Count - 1; i >= 0; i--)
        {
            var input = events[i];
            var binding = (input.Kind, input.Key, input.Button);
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
        Clear();
    }

    public void Dispose() => Uninstall();

    internal static bool ShouldFire(TriggerKind kind, uint flags) => kind switch
    {
        TriggerKind.Key => (flags & KeyboardInjected) == 0,
        TriggerKind.MouseButton => (flags & MouseInjected) == 0,
        _ => false,
    };

    private static bool ModifiersDown() =>
        WindowsInput.IsDown(Keys.ControlKey) || WindowsInput.IsDown(Keys.ShiftKey) ||
        WindowsInput.IsDown(Keys.Menu) || WindowsInput.IsDown(Keys.LWin) || WindowsInput.IsDown(Keys.RWin);

    private IntPtr KeyboardCallback(int code, IntPtr message, IntPtr data)
    {
        int kind = message.ToInt32();
        if (code == 0 && armed() && kind is 0x0100 or 0x0101 or 0x0104 or 0x0105)
        {
            var native = Marshal.PtrToStructure<KeyboardData>(data);
            if (ShouldFire(TriggerKind.Key, native.Flags))
            {
                bool down = kind is 0x0100 or 0x0104;
                var input = new TriggerEvent(TriggerKind.Key, down, (Keys)native.Key);
                if (bound(input))
                    queue.Enqueue(new TriggerEvent(input.Kind, down, input.Key,
                        modified: down && ((native.Flags & KeyboardAltDown) != 0 || ModifiersDown())));
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private IntPtr MouseCallback(int code, IntPtr message, IntPtr data)
    {
        int kind = message.ToInt32();
        if (code == 0 && armed() && kind is >= 0x0201 and <= 0x0208)
        {
            var button = kind switch
            {
                0x0201 or 0x0202 => ClickButton.Left,
                0x0204 or 0x0205 => ClickButton.Right,
                0x0207 or 0x0208 => ClickButton.Middle,
                _ => (ClickButton?)null
            };
            if (button is ClickButton key)
            {
                var native = Marshal.PtrToStructure<MouseData>(data);
                bool down = kind is 0x0201 or 0x0204 or 0x0207;
                var input = new TriggerEvent(TriggerKind.MouseButton, down, button: key);
                if (ShouldFire(input.Kind, native.Flags) && bound(input))
                    queue.Enqueue(new TriggerEvent(input.Kind, down, button: key, modified: down && ModifiersDown()));
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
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
