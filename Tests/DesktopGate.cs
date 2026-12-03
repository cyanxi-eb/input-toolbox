using System;

namespace KeyboardTyper.Checks;

internal static class DesktopGate
{
    internal static bool TrySkip(string mode, out string reason)
    {
        if (!TryDescribe(out reason)) return false;
        Console.WriteLine("RESULT: SKIPPED " + mode);
        Console.WriteLine("Desktop checks skipped: " + reason + ". Unlock the Windows session and rerun.");
        return true;
    }

    internal static bool TryDescribe(out string reason)
    {
        IntPtr foreground = WindowsInput.GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            reason = "no foreground window (GetForegroundWindow()==0), the desktop is unavailable";
            return true;
        }
        string title = WindowsInput.WindowTitle(foreground);
        if (title.IndexOf("锁屏", StringComparison.Ordinal) >= 0 ||
            title.IndexOf("Lock Screen", StringComparison.OrdinalIgnoreCase) >= 0 ||
            title.IndexOf("Default Lock", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            reason = "the Windows session is locked (foreground is '" + title + "')";
            return true;
        }
        reason = "";
        return false;
    }
}
