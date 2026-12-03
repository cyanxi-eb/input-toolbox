using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class InputBroker : IDisposable
{
    private readonly object gate = new();
    private readonly Dictionary<Keys, Dictionary<Guid, long>> heldKeys = [];
    private readonly Dictionary<ClickButton, Dictionary<Guid, long>> heldButtons = [];
    private readonly Func<Keys, bool, bool> keyEvent;
    private readonly bool useKeyEventsForTap;
    private readonly Func<ClickButton, bool, bool> buttonEvent;
    private readonly Func<long> now;
    private readonly Func<Point, ClickButton, bool> click;
    private readonly System.Threading.Timer watchdog;
    private bool disposed;
    private string? fault;

    internal event Action<string>? Fault;
    internal event Action<Guid, string>? HoldExpired;
    internal InputBroker(Func<Keys, bool, bool>? keys = null, Func<ClickButton, bool, bool>? buttons = null,
        Func<long>? milliseconds = null, Func<Point, ClickButton, bool>? click = null)
    {
        useKeyEventsForTap = keys != null;
        keyEvent = keys ?? ((key, down) => down ? WindowsInput.KeyDown(key) : WindowsInput.KeyUp(key));
        buttonEvent = buttons ?? ((button, down) => down ? WindowsInput.MouseDown(button) : WindowsInput.MouseUp(button));
        this.click = click ?? WindowsInput.SendClick;
        now = milliseconds ?? (() => clock.ElapsedMilliseconds);
        watchdog = new System.Threading.Timer(_ => InspectHolds(), null, 500, 500);
        AppDomain.CurrentDomain.ProcessExit += OnExit;
    }

    private readonly Stopwatch clock = Stopwatch.StartNew();
    private void OnExit(object? sender, EventArgs args) => ReleaseAll();

    private bool Checked(bool success)
    {
        if (!success)
        {
            fault = $"Windows 输入失败（Win32 {WindowsInput.LastError}）。若目标窗口以管理员权限运行，请以管理员身份重启工具箱。";
            Fault?.Invoke(fault);
        }
        return success;
    }

    internal string? TakeFault()
    {
        lock (gate)
        {
            var message = fault;
            fault = null;
            return message;
        }
    }

    private bool Change<T>(Dictionary<T, Dictionary<Guid, long>> held, Guid owner, T item, bool down,
        Func<T, bool, bool> inject) where T : struct
    {
        lock (gate)
        {
            if (disposed)
                return false;
            held.TryGetValue(item, out var owners);
            if (down)
            {
                if (owners == null)
                {
                    if (!Checked(inject(item, true)))
                        return false;
                    held.Add(item, owners = []);
                }
                if (owners.ContainsKey(owner))
                    return false;
                owners.Add(owner, now());
            }
            else if (owners != null && owners.ContainsKey(owner))
            {
                if (owners.Count == 1 && !ReleasePhysical(item, inject))
                    return false; // Keep the entry so cleanup can retry a rejected release.
                owners.Remove(owner);
                if (owners.Count == 0)
                    held.Remove(item);
            }
            return true;
        }
    }

    private bool ReleasePhysical<T>(T item, Func<T, bool, bool> inject)
    {
        bool sent;
        try
        {
            sent = inject(item, false);
        }
        catch (Exception)
        {
            fault = "释放按住的输入时发生错误。";
            Fault?.Invoke(fault);
            return false;
        }
        return Checked(sent);
    }

    internal bool PressKey(Guid owner, Keys key) => Change(heldKeys, owner, key, true, keyEvent);
    internal bool ReleaseKey(Guid owner, Keys key) => Change(heldKeys, owner, key, false, keyEvent);
    internal bool PressButton(Guid owner, ClickButton button) => Change(heldButtons, owner, button, true, buttonEvent);
    internal bool ReleaseButton(Guid owner, ClickButton button) => Change(heldButtons, owner, button, false, buttonEvent);

    internal bool SetChord(Guid owner, Modifiers modifiers, Keys key, bool down)
    {
        var keys = WindowsInput.Chord(modifiers, key);
        if (!down)
            keys.Reverse();
        lock (gate)
            foreach (var part in keys)
            {
                if (down && heldKeys.TryGetValue(part, out var owners) && owners.ContainsKey(owner))
                    continue;
                if (!(down ? PressKey(owner, part) : ReleaseKey(owner, part)))
                    return false;
            }
        return true;
    }

    internal bool TapKeys(Guid owner, Modifiers modifiers, Keys key)
    {
        lock (gate)
        {
            if (!useKeyEventsForTap && !WindowsInput.Chord(modifiers, key).Any(heldKeys.ContainsKey))
                return Checked(WindowsInput.SendKeys(modifiers, key));
            bool sent = SetChord(owner, modifiers, key, true);
            return ReleaseOwner(owner) && sent;
        }
    }

    internal bool TapButton(Point point, ClickButton button)
    {
        lock (gate)
            return heldButtons.ContainsKey(button) ? MoveTo(point) : Checked(click(point, button));
    }

    internal bool MoveTo(Point point)
    {
        lock (gate) return Checked(WindowsInput.MoveTo(point));
    }

    internal bool Wheel(int delta)
    {
        lock (gate) return Checked(WindowsInput.Wheel(delta));
    }

    internal bool Text(string text, ref int offset)
    {
        lock (gate) return Checked(WindowsInput.SendBatch(text, ref offset));
    }

    private static readonly Keys[] GuardedModifiers = [Keys.LControlKey, Keys.RControlKey, Keys.LMenu,
        Keys.RMenu, Keys.LShiftKey, Keys.RShiftKey, Keys.LWin, Keys.RWin];

    internal bool ForeignModifiersDown(Func<Keys, bool> isDown)
    {
        lock (gate)
            return GuardedModifiers.Any(k => !heldKeys.ContainsKey(k) && isDown(k));
    }

    internal bool ReleaseOwner(Guid owner)
    {
        lock (gate)
        {
            bool released = true;
            foreach (var key in heldKeys.Keys.Reverse().ToArray())
                released &= ReleaseKey(owner, key);
            foreach (var button in heldButtons.Keys.ToArray())
                released &= ReleaseButton(owner, button);
            return released;
        }
    }

    internal bool ReleaseAll()
    {
        lock (gate)
        {
            bool released = true;
            foreach (var owner in heldKeys.Values.Concat(heldButtons.Values).SelectMany(x => x.Keys).Distinct().ToArray())
                released &= ReleaseOwner(owner);
            return released;
        }
    }

    internal bool HoldsKey(Keys key)
    {
        lock (gate) return heldKeys.ContainsKey(key);
    }

    internal bool HoldsButton(ClickButton button)
    {
        lock (gate) return heldButtons.ContainsKey(button);
    }

    internal void Touch(Guid owner)
    {
        lock (gate)
        {
            if (disposed)
                return;
            long timestamp = now();
            foreach (var owners in heldKeys.Values.Concat(heldButtons.Values))
                if (owners.ContainsKey(owner))
                    owners[owner] = timestamp;
        }
    }

    internal void InspectHolds()
    {
        lock (gate)
        {
            if (disposed)
                return;
            long cutoff = now() - 15000;
            var expired = heldKeys.Values.Concat(heldButtons.Values).SelectMany(x => x)
                .Where(x => x.Value <= cutoff).Select(x => x.Key).Distinct().ToArray();
            if (expired.Length == 0)
                return;
            // Expiration runs on the watchdog thread. Keep its errors with the affected owner.
            string? pendingFault = fault;
            try
            {
                foreach (var owner in expired)
                {
                    fault = null;
                    if (ReleaseOwner(owner))
                    {
                        const string message = "输入引擎 15 秒无响应，已释放按住的键。";
                        Fault?.Invoke(message);
                        HoldExpired?.Invoke(owner, message);
                    }
                    else
                        HoldExpired?.Invoke(owner, fault ?? "输入引擎无响应，无法释放按住的键。");
                }
            }
            finally
            {
                fault = pendingFault;
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            watchdog.Dispose();
            ReleaseAll();
            disposed = true;
            AppDomain.CurrentDomain.ProcessExit -= OnExit;
        }
    }
}
