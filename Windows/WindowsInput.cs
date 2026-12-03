using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace KeyboardTyper;

internal static class WindowsInput
{
    internal const int HotkeyMessage = 0x0312;
    internal const uint ForegroundChanged = 0x0003;
    private const uint SkipOwnProcess = 0x0002;
    private const uint NoRepeat = 0x4000;
    private const uint KeyboardInput = 1;
    private const uint KeyUpFlag = 2;
    private const uint Unicode = 4;
    private const int BatchSize = 16;

    internal delegate void ForegroundHandler(IntPtr hook, uint eventType, IntPtr window,
        int objectId, int childId, uint eventThread, uint eventTime);

    internal static IntPtr WatchForeground(ForegroundHandler callback) =>
        SetWinEventHook(ForegroundChanged, ForegroundChanged, IntPtr.Zero, callback, 0, 0, SkipOwnProcess);

    internal static bool RegisterShortcut(IntPtr window, int id, Hotkey hotkey) =>
        RegisterHotKey(window, id, (uint)hotkey.Modifiers | NoRepeat, (uint)hotkey.Key);

    internal static InputTarget TargetFromWindow(IntPtr window)
    {
        GetWindowThreadProcessId(window, out uint process);
        return new InputTarget(window, process);
    }

    internal static InputTarget TargetFromPoint(Point point)
    {
        IntPtr window = GetAncestor(WindowFromPoint(point), 2);
        return TargetFromWindow(window);
    }

    internal static string WindowTitle(IntPtr window)
    {
        var title = new StringBuilder(256);
        GetWindowText(window, title, title.Capacity);
        return title.Length == 0 ? "未命名窗口" : title.ToString();
    }

    internal static bool IsDesktopSwitcher(IntPtr window)
    {
        var windowClass = new StringBuilder(64);
        GetClassName(window, windowClass, windowClass.Capacity);
        return windowClass.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "MultitaskingViewFrame" or "TaskSwitcherWnd" or "Progman";
    }

    internal static IntPtr FocusedControl(IntPtr window, uint expectedProcess)
    {
        uint thread = GetWindowThreadProcessId(window, out uint process);
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        return thread != 0 && process == expectedProcess && GetGUIThreadInfo(thread, ref info)
            ? info.Focus : IntPtr.Zero;
    }

    internal static bool IsDown(Keys key) => (GetAsyncKeyState((int)key) & 0x8000) != 0;

    internal static bool SendBatch(string text, ref int offset)
    {
        int count = Math.Min(BatchSize, text.Length - offset);
        int end = offset + count;
        if (end < text.Length && char.IsSurrogatePair(text[end - 1], text[end]))
            count--;

        var events = new Input[count * 2];
        for (int index = 0; index < count; index++)
        {
            char character = text[offset + index];
            events[index * 2] = Input.ForCharacter(character, Unicode);
            events[index * 2 + 1] = Input.ForCharacter(character, Unicode | KeyUpFlag);
        }

        int inputSize = Marshal.SizeOf<Input>();
        uint sent = CallSendInput((uint)events.Length, events, inputSize);
        if (sent != events.Length)
            LastError = Marshal.GetLastWin32Error();
        if ((sent & 1) != 0)
            CallSendInput(1, new[] { events[sent] }, inputSize);

        offset += (int)sent / 2;
        return sent == events.Length;
    }

    internal static List<Keys> Chord(Modifiers modifiers, Keys key)
    {
        var keys = new List<Keys>(5);
        if (modifiers.HasFlag(Modifiers.Ctrl)) keys.Add(Keys.LControlKey);
        if (modifiers.HasFlag(Modifiers.Alt)) keys.Add(Keys.LMenu);
        if (modifiers.HasFlag(Modifiers.Shift)) keys.Add(Keys.LShiftKey);
        if (modifiers.HasFlag(Modifiers.Win)) keys.Add(Keys.LWin);
        keys.Add(key);

        return keys;
    }

    internal static bool SendKeys(Modifiers modifiers, Keys key)
    {
        var keys = Chord(modifiers, key);
        var events = new Input[keys.Count * 2];
        for (int i = 0; i < keys.Count; i++)
        {
            events[i] = Input.ForKey(keys[i], 0);
            events[events.Length - 1 - i] = Input.ForKey(keys[i], KeyUpFlag);
        }

        return SendInputs(events, sent =>
        {
            int held = Math.Min(sent, events.Length - sent);
            for (int i = held - 1; i >= 0; i--)
                KeyUp(keys[i]);
        });
    }

    internal static bool KeyDown(Keys key) => SendInputs([Input.ForKey(key, 0)]);
    internal static bool KeyUp(Keys key) => SendInputs([Input.ForKey(key, KeyUpFlag)]);
    internal static bool MouseDown(ClickButton button) => SendInputs([Input.ForMouse(ButtonFlag(button))]);
    internal static bool MouseUp(ClickButton button) => SendInputs([Input.ForMouse(ButtonFlag(button) << 1)]);
    internal static bool Wheel(int delta) => SendInputs([Input.ForMouse(0x0800, data: unchecked((uint)delta))]);
    internal static bool MoveTo(Point point) => SendInputs([AbsoluteMove(point)]);

    internal static bool SendInputs(Input[] events, Action<int>? recover = null)
    {
        int sent = SendInputCount(events);
        if (sent == events.Length)
            return true;
        int error = LastError;
        recover?.Invoke(sent);
        LastError = error;
        return false;
    }

    private static long sendInputCalls;
    internal static long SendInputCalls => System.Threading.Interlocked.Read(ref sendInputCalls);

    private static uint CallSendInput(uint count, Input[] inputs, int inputSize)
    {
        System.Threading.Interlocked.Increment(ref sendInputCalls);
        return SendInput(count, inputs, inputSize);
    }

    internal static int SendInputCount(Input[] inputs)
    {
        int sent = (int)CallSendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent != inputs.Length)
            LastError = Marshal.GetLastWin32Error();
        return sent;
    }

    internal static Input KeyInput(Keys key, bool down) => Input.ForKey(key, down ? 0 : KeyUpFlag);
    internal static Input ButtonInput(ClickButton button, bool down) =>
        Input.ForMouse(down ? ButtonFlag(button) : ButtonFlag(button) << 1);
    internal static Input WheelInput(int delta) => Input.ForMouse(0x0800, data: unchecked((uint)delta));

    [ThreadStatic] internal static int LastError;

    internal static bool CanClick(InputTarget target, Point point)
    {
        if (!IsOnScreen(point))
            return false;
        if (target.Window == IntPtr.Zero)
            return true;

        return GetAncestor(WindowFromPoint(point), 2) == target.Window;
    }

    internal static bool IsOnScreen(Point point) =>
        Screen.AllScreens.Any(screen => screen.Bounds.Contains(point));

    internal static Point? ResolveClickPoint(InputTarget target, MacroStep step)
        => ResolvePoint(target, step.Coordinate, step.X, step.Y);

    internal static Point? ResolvePoint(InputTarget target, ClickCoordinate coordinate, int x, int y)
    {
        if (coordinate == ClickCoordinate.Screen)
            return new Point(x, y);
        var bounds = new RECT();
        return target.Window != IntPtr.Zero && GetWindowRect(target.Window, ref bounds)
            ? new Point(bounds.Left + x, bounds.Top + y) : null;
    }

    internal static bool TryGetWindowBounds(IntPtr window, out Rectangle bounds)
    {
        var rectangle = new RECT();
        bool result = window != IntPtr.Zero && GetWindowRect(window, ref rectangle);
        bounds = result ? Rectangle.FromLTRB(rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom) :
            Rectangle.Empty;
        return result;
    }

    internal static Input AbsoluteMove(Point point)
    {
        Rectangle desktop = SystemInformation.VirtualScreen;
        int x = (int)((point.X - desktop.Left + 0.5) * 65536 / desktop.Width);
        int y = (int)((point.Y - desktop.Top + 0.5) * 65536 / desktop.Height);
        return Input.ForMouse(0x0001 | 0x4000 | 0x8000, x, y);
    }

    internal static uint ButtonFlag(ClickButton button) => button switch
    {
        ClickButton.Left => 0x0002,
        ClickButton.Right => 0x0008,
        _ => 0x0020,
    };

    internal static bool SendClick(Point point, ClickButton button)
    {
        uint down = ButtonFlag(button);
        return SendInputs([AbsoluteMove(point), Input.ForMouse(down), Input.ForMouse(down << 1)],
            sent => { if (sent == 2) MouseUp(button); });
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Input
    {
        public uint Type;
        public InputData Data;

        public static Input ForCharacter(char character, uint flags) => new()
        {
            Type = KeyboardInput,
            Data = new InputData { Keyboard = new KeyboardEvent { Scan = character, Flags = flags } },
        };

        public static Input ForKey(Keys key, uint flags)
        {
            const uint ExtendedKey = 1;
            if (key is Keys.LWin or Keys.Insert or Keys.Delete or Keys.Home or Keys.End
                or Keys.PageUp or Keys.PageDown or Keys.Up or Keys.Down or Keys.Left or Keys.Right)
                flags |= ExtendedKey;
            return new Input
            {
                Type = KeyboardInput,
                Data = new InputData { Keyboard = new KeyboardEvent { VirtualKey = (ushort)key, Flags = flags } },
            };
        }

        public static Input ForMouse(uint flags, int x = 0, int y = 0, uint data = 0) => new()
        {
            Data = new InputData { Mouse = new MouseEvent { X = x, Y = y, Flags = flags, MouseData = data } },
        };
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct InputData
    {
        [FieldOffset(0)] public KeyboardEvent Keyboard;
        // INPUT uses the size of its largest union member, even for keyboard events.
        [FieldOffset(0)] public MouseEvent Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KeyboardEvent
    {
        public ushort VirtualKey;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MouseEvent
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size;
        public uint Flags;
        public IntPtr Active;
        public IntPtr Focus;
        public IntPtr Capture;
        public IntPtr MenuOwner;
        public IntPtr MoveSize;
        public IntPtr Caret;
        public int CaretLeft;
        public int CaretTop;
        public int CaretRight;
        public int CaretBottom;
    }

    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    internal static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, ref RECT rectangle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("kernel32.dll")]
    internal static extern uint GetCurrentProcessId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int maxLength);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder className, int maxLength);

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, [In] Input[] inputs, int inputSize);

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    internal static extern bool UnregisterHotKey(IntPtr window, int id);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint firstEvent, uint lastEvent, IntPtr module,
        ForegroundHandler callback, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    internal static extern bool UnhookWinEvent(IntPtr hook);
}
