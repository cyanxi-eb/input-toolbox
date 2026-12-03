using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace KeyboardTyper;

internal static class PowerGuard
{
    static PowerGuard() => AppDomain.CurrentDomain.ProcessExit += (_, _) => ReleaseAll();

    private const uint Continuous = 0x80000000;
    private const uint SystemRequired = 0x00000001;
    private const uint DisplayRequired = 0x00000002;
    private static readonly object Gate = new();
    private static int count;

    internal static int Count { get { lock (Gate) return count; } }

    internal static void Acquire(bool keepScreenOn)
    {
        lock (Gate)
        {
            count++;
            SetThreadExecutionState(Continuous | SystemRequired | (keepScreenOn ? DisplayRequired : 0));
        }
    }

    internal static void Release()
    {
        lock (Gate)
        {
            if (count == 0)
                return;
            if (--count == 0)
                SetThreadExecutionState(Continuous);
        }
    }

    internal static void ReleaseAll()
    {
        lock (Gate)
        {
            count = 0;
            SetThreadExecutionState(Continuous);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
