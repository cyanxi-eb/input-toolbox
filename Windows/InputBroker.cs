using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using System.Threading;

namespace KeyboardTyper;

internal sealed class InputBroker : IDisposable
{
    private readonly object gate = new();
    private readonly Dictionary<Keys, Dictionary<Guid, long>> heldKeys = [];
    private readonly Dictionary<Keys, WindowsInput.Input> keyPackets = [];
    private readonly Dictionary<ClickButton, Dictionary<Guid, long>> heldButtons = [];
    private readonly Func<Keys, bool, bool> keyEvent;
    private readonly bool useKeyEventsForTap;
    private readonly bool batchKeys, batchButtons, batchClicks;
    private readonly Func<WindowsInput.Input[], int> sendBatch;
    private readonly uint mouseMessageTag;
    private InputBatch? batch;
    private readonly Func<ClickButton, bool, bool> buttonEvent;
    private readonly Func<long> now;
    private readonly Func<Point, ClickButton, bool> click;
    private readonly System.Threading.Timer watchdog;
    private int watchdogMs = 15000;
    private bool disposed;
    private string? fault;

    private InputBatch? LocalBatch => batch is { } active && active.ThreadId == System.Threading.Thread.CurrentThread.ManagedThreadId
        ? active : null;

    internal event Action<string>? Fault;
    internal event Action<Guid, string>? HoldExpired;
    internal InputBroker(Func<Keys, bool, bool>? keys = null, Func<ClickButton, bool, bool>? buttons = null,
        Func<long>? milliseconds = null, Func<Point, ClickButton, bool>? click = null,
        Func<WindowsInput.Input[], int>? sendBatch = null, uint mouseMessageTag = 0)
    {
        useKeyEventsForTap = keys != null || sendBatch != null;
        batchKeys = keys == null;
        batchButtons = buttons == null;
        batchClicks = click == null;
        this.sendBatch = sendBatch ?? WindowsInput.SendInputCount;
        this.mouseMessageTag = mouseMessageTag;
        keyEvent = keys ?? ((key, down) => this.sendBatch([EncodeKey(key, down)]) == 1);
        buttonEvent = buttons ?? ((button, down) => this.sendBatch([WindowsInput.ButtonInput(button, down)]) == 1);
        this.click = click ?? ((point, button) => WindowsInput.SendClick(point, button));
        now = milliseconds ?? (() => clock.ElapsedMilliseconds);
        watchdog = new System.Threading.Timer(_ => InspectHolds(), null, 500, 500);
        AppDomain.CurrentDomain.ProcessExit += OnExit;
    }

    private readonly Stopwatch clock = Stopwatch.StartNew();
    private void OnExit(object? sender, EventArgs args)
    {
        lock (gate)
        {
            batch?.Flush();
            ReleaseAll();
        }
    }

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
                    if (!(TryQueue(item, true) || Checked(inject(item, true))))
                        return false;
                    held.Add(item, owners = []);
                }
                if (owners.ContainsKey(owner))
                    return false;
                TrackOwnership(item);
                owners.Add(owner, now());
            }
            else if (owners != null && owners.ContainsKey(owner))
            {
                if (owners.Count == 1 && !(TryQueue(item, false) || ReleasePhysical(item, inject)))
                    return false; // Keep the entry so cleanup can retry a rejected release.
                TrackOwnership(item);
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

    internal bool PressKey(Guid owner, Keys key) => Change(heldKeys, owner, MacroKeys.Normalize(key), true, keyEvent);
    internal bool ReleaseKey(Guid owner, Keys key) => Change(heldKeys, owner, MacroKeys.Normalize(key), false, keyEvent);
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
            if (LocalBatch == null && !useKeyEventsForTap && !WindowsInput.Chord(modifiers, key).Any(heldKeys.ContainsKey))
                return Checked(WindowsInput.SendKeys(modifiers, key));
            bool sent = SetChord(owner, modifiers, key, true);
            return ReleaseOwner(owner) && sent;
        }
    }

    internal bool TapButton(Guid owner, Point? point, ClickButton button)
    {
        lock (gate)
        {
            if (heldButtons.ContainsKey(button))
                return point is not Point heldPosition || MoveTo(heldPosition);
            if (LocalBatch is { } active && batchClicks && batchButtons)
            {
                if (point is Point position)
                    active.Add(new PendingInput(WindowsInput.AbsoluteMove(position)));
                active.Add(new PendingInput(WindowsInput.ButtonInput(button, true), Button: button, Down: true));
                active.Add(new PendingInput(WindowsInput.ButtonInput(button, false), Button: button, Down: false));
                return true;
            }
            if (point is Point target)
                return Checked(click(target, button));
            return PressButton(owner, button) && ReleaseButton(owner, button);
        }
    }

    internal bool MoveTo(Point point)
    {
        lock (gate)
        {
            if (LocalBatch is not { } active)
                return Checked(WindowsInput.MoveTo(point));
            active.Add(new PendingInput(WindowsInput.AbsoluteMove(point)));
            return true;
        }
    }

    internal bool Wheel(int delta)
    {
        lock (gate)
        {
            if (LocalBatch is not { } active)
                return Checked(WindowsInput.Wheel(delta));
            active.Add(new PendingInput(WindowsInput.WheelInput(delta)));
            return true;
        }
    }

    internal bool Text(string text, ref int offset)
    {
        lock (gate)
        {
            // Text remains exclusive and must follow earlier queued pointer and key actions.
            var active = LocalBatch;
            active?.Flush();
            if (active != null && active.FailedRuns.Contains(active.RunId))
                return false;
            return Checked(WindowsInput.SendBatch(text, ref offset));
        }
    }

    private bool TryQueue<T>(T item, bool down) where T : struct
    {
        if (LocalBatch is not { } active)
            return false;
        if (item is Keys key && batchKeys)
            active.Add(new PendingInput(EncodeKey(key, down), Key: key, Down: down));
        else if (item is ClickButton button && batchButtons)
            active.Add(new PendingInput(WindowsInput.ButtonInput(button, down), Button: button, Down: down));
        else
            return false;
        return true;
    }

    private WindowsInput.Input EncodeKey(Keys key, bool down)
    {
        // A held key must be released with the same scan code, even after a
        // foreground/layout change or when the watchdog runs on another thread.
        if (down || !keyPackets.TryGetValue(key, out var input))
            keyPackets[key] = input = WindowsInput.KeyInput(key, true);
        return WindowsInput.KeyEdge(input, down);
    }

    private void TrackOwnership<T>(T item) where T : struct
    {
        if ((item is Keys && batchKeys) || (item is ClickButton && batchButtons))
            LocalBatch?.TrackRun();
    }

    internal readonly struct PendingInput(WindowsInput.Input input, Keys? Key = null,
        ClickButton? Button = null, bool Down = false)
    {
        internal readonly WindowsInput.Input Input = input;
        internal Keys? PhysicalKey { get; } = Key;
        internal ClickButton? PhysicalButton { get; } = Button;
        internal bool IsDown { get; } = Down;
    }

    internal InputBatch Batch() => new(this);

    internal sealed class InputBatch : IDisposable
    {
        private readonly InputBroker broker;
        private readonly List<PendingInput> pending = [];
        private readonly HashSet<Guid> participants = [];
        internal readonly HashSet<Guid> FailedRuns = [];
        internal Guid RunId;
        internal readonly int ThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
        private bool disposed;

        internal InputBatch(InputBroker broker)
        {
            this.broker = broker;
            lock (broker.gate)
            {
                if (broker.batch != null)
                    throw new InvalidOperationException("Input batch already open.");
                broker.batch = this;
            }
        }

        internal void TrackRun() => participants.Add(RunId);
        internal void Add(PendingInput input)
        {
            TrackRun();
            pending.Add(input);
        }

        internal void Flush()
        {
            if (pending.Count == 0)
            {
                participants.Clear();
                return;
            }

            int sent = 0;
            try
            {
                var inputs = pending.Select(input => input.Input).ToArray();
                if (broker.mouseMessageTag != 0)
                    for (int i = 0; i < inputs.Length; i++)
                        if (inputs[i].Type == 0)
                            inputs[i].Data.Mouse.ExtraInfo = new UIntPtr(broker.mouseMessageTag);
                sent = broker.sendBatch(inputs);
            }
            catch (Exception)
            {
                // An unsuccessful native submission leaves the queued inputs unconfirmed.
            }
            if (sent != pending.Count)
            {
                FailedRuns.UnionWith(participants);
                broker.Reconcile(pending, sent);
            }
            pending.Clear();
            participants.Clear();
        }

        public void Dispose()
        {
            lock (broker.gate)
            {
                if (disposed)
                    return;
                try { Flush(); }
                finally
                {
                    disposed = true;
                    broker.batch = null;
                }
            }
        }
    }

    private void Reconcile(List<PendingInput> pending, int sent)
    {
        // SendInput reports an accepted prefix. Recover only inputs touched by that batch.
        var keys = new Dictionary<Keys, (bool Down, WindowsInput.Input Packet)>();
        var buttons = new Dictionary<ClickButton, bool>();
        for (int i = 0; i < pending.Count; i++)
        {
            var input = pending[i];
            if (input.PhysicalKey is Keys key)
            {
                if (i < sent || !keys.ContainsKey(key))
                    keys[key] = (i < sent ? input.IsDown : !input.IsDown, input.Input);
            }
            if (input.PhysicalButton is ClickButton button)
            {
                if (i < sent || !buttons.ContainsKey(button))
                    buttons[button] = i < sent ? input.IsDown : !input.IsDown;
            }
        }
        foreach (var item in keys)
        {
            if (item.Value.Down)
                keyPackets[item.Key] = item.Value.Packet;
            RepairHold(heldKeys, item.Key, item.Value.Down, WindowsInput.KeyEdge(item.Value.Packet, false));
        }
        foreach (var item in buttons)
            RepairHold(heldButtons, item.Key, item.Value, WindowsInput.ButtonInput(item.Key, false));
    }

    private void RepairHold<T>(Dictionary<T, Dictionary<Guid, long>> held, T item, bool down,
        WindowsInput.Input release) where T : struct
    {
        if (!down)
            held.Remove(item);
        else if (!held.ContainsKey(item))
        {
            bool released;
            try { released = sendBatch([release]) == 1; }
            catch (Exception) { released = false; }
            if (!released)
                held[item] = new Dictionary<Guid, long> { [Guid.Empty] = long.MinValue };
        }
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

    internal void ConfigureWatchdog(int milliseconds) => Interlocked.Exchange(ref watchdogMs, Math.Max(5000, milliseconds));

    internal bool HoldsKey(Keys key)
    {
        lock (gate) return heldKeys.ContainsKey(MacroKeys.Normalize(key));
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
            int threshold = Volatile.Read(ref watchdogMs);
            long cutoff = now() - threshold;
            var expired = heldKeys.Values.Concat(heldButtons.Values).SelectMany(x => x)
                .Where(x => x.Value <= cutoff).Select(x => x.Key).Distinct().ToArray();
            if (expired.Length == 0)
                return;

            // Resolve a queued native prefix before the watchdog releases physical holds.
            batch?.Flush();
            // Expiration runs on the watchdog thread. Keep its errors with the affected owner.
            string? pendingFault = fault;
            try
            {
                foreach (var owner in expired)
                {
                    var inputs = heldKeys.Where(pair => pair.Value.ContainsKey(owner))
                        .Select(pair => Hotkey.KeyName(pair.Key))
                        .Concat(heldButtons.Where(pair => pair.Value.ContainsKey(owner))
                            .Select(pair => MacroStep.ButtonName(pair.Key)));
                    string held = string.Join("、", inputs);
                    fault = null;
                    if (ReleaseOwner(owner))
                    {
                        string message = $"输入引擎 {threshold / 1000.0:0.###} 秒无响应，已释放按住的键：{held}。";
                        Fault?.Invoke(message);
                        HoldExpired?.Invoke(owner, message);
                    }
                    else
                        HoldExpired?.Invoke(owner, $"输入引擎 {threshold / 1000.0:0.###} 秒无响应，无法释放 {held}。" +
                            (fault is null ? "" : " " + fault));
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
