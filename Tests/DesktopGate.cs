using System;
using System.Runtime.InteropServices;

namespace KeyboardTyper.Checks;

internal static class DesktopGate
{
    internal static bool TrySkip(string mode, out string reason)
    {
        if (!TryDescribe(out reason)) return false;
        Skip(mode, reason);
        return true;
    }

    internal static void Skip(string mode, string reason)
    {
        Console.WriteLine("RESULT: SKIPPED " + mode);
        Console.WriteLine("Desktop checks skipped: " + reason + ". Unlock the Windows session and rerun.");
    }

    internal static bool TryDescribe(out string reason)
    {
        IntPtr input = OpenInputDesktop(0, false, 1);
        if (input == IntPtr.Zero)
        {
            reason = "the input desktop is locked or unavailable";
            return true;
        }
        try
        {
            string? name = DesktopName(input);
            string? current = DesktopName(GetThreadDesktop(GetCurrentThreadId()));
            if (name is null || !string.Equals(name, current, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(name, "Default", StringComparison.OrdinalIgnoreCase))
            {
                reason = "the test is outside the interactive Windows desktop";
                return true;
            }
            if (WindowsInput.GetForegroundWindow() == IntPtr.Zero)
            {
                reason = "the interactive desktop has no foreground window";
                return true;
            }
            reason = "";
            return false;
        }
        finally { CloseDesktop(input); }
    }

    private static string? DesktopName(IntPtr handle)
    {
        const int nameIndex = 2, bufferBytes = 512;
        var name = new System.Text.StringBuilder(bufferBytes / 2);
        return GetUserObjectInformation(handle, nameIndex, name, bufferBytes, out _) ? name.ToString() : null;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll")]
    private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int index, System.Text.StringBuilder buffer,
        int length, out int needed);
}
