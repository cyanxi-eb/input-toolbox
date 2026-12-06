using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace KeyboardTyper;

internal sealed class G502ButtonSession : IDisposable
{
    private static readonly SemaphoreSlim deviceLease = new(1);
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentQueue<TriggerHooks.TriggerEvent> edges = new();
    private readonly bool capture;
    private readonly Task worker;
    private volatile int wanted;
    private volatile string? error;
    private int physical, delivered;

    internal G502ButtonSession(bool capture = false)
    {
        this.capture = capture;
        worker = Task.Run(Run);
    }

    internal string? Error => error;
    internal int Mask { set => wanted = value & TriggerInput.G502Mask; }

    internal void Drain(Action<TriggerHooks.TriggerEvent, bool> handle)
    {
        if (edges.IsEmpty)
            return;
        var pending = new List<TriggerHooks.TriggerEvent>();
        while (edges.TryDequeue(out var input))
            pending.Add(input);
        TriggerHooks.DispatchBatch(pending, handle);
    }

    private void Run()
    {
        while (!stop.IsCancellationRequested)
        {
            if (!capture && wanted == 0)
            {
                stop.Token.WaitHandle.WaitOne(35);
                continue;
            }
            if (!deviceLease.Wait(150))
                continue;
            try
            {
                bool ghub = GHubActive();
                if (ghub && !capture)
                    throw new IOException("G502 直连触发需要退出 G HUB 后台代理，避免原按钮动作同时执行。");
                using var device = G502Hid.Open();
                device.Initialize();
                Listen(device, ghub);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
            {
                error = failure.Message;
            }
            finally
            {
                Publish(0, 0);
                physical = 0;
                deviceLease.Release();
            }
            if (error is not null)
                stop.Token.WaitHandle.WaitOne(1250);
        }
    }

    private void Listen(G502Hid device, bool ghub)
    {
        byte oldMode = 0;
        bool modeChanged = false, spyStarted = false;
        byte[]? before = null, applied = null;
        try
        {
            if (!capture)
            {
                oldMode = device.Mode;
                if (oldMode is not (1 or 2))
                    throw new IOException("G502 HERO 报告了未知的按键模式。");
                before = device.Mapping;
                if (oldMode == 1)
                {
                    modeChanged = true;
                    device.SetMode(2);
                    if (device.Mode != 2)
                        throw new IOException("G502 HERO 未进入软件按键模式。");
                }
            }
            if (!ghub)
            {
                spyStarted = true;
                device.StartSpy();
            }
            error = null;
            int enabled = 0;
            var check = Stopwatch.StartNew();
            while (!stop.IsCancellationRequested)
            {
                int next = capture ? TriggerInput.G502Mask : wanted;
                if (next == 0)
                    break;
                if (enabled != next)
                {
                    if (before is not null)
                    {
                        var mapping = BuildMapping(before, next);
                        if (!mapping.SequenceEqual(applied ?? before))
                        {
                            applied = mapping;
                            device.Mapping = mapping;
                            if (!device.Mapping.SequenceEqual(mapping))
                                throw new IOException("G502 HERO 未应用按键拦截设置。");
                        }
                    }
                    // An already held button cannot start a second run after a binding changes.
                    Publish(physical, enabled & next);
                    enabled = next;
                }
                if (device.ReadMask(30) is int mask)
                    Publish(mask, enabled);
                if (!capture && check.ElapsedMilliseconds >= 1000)
                {
                    check.Restart();
                    if (GHubActive())
                        throw new IOException("G HUB 已启动，G502 直连触发已暂停。");
                }
            }
        }
        finally
        {
            Publish(physical, 0);
            try
            {
                if (applied is not null && before is not null && device.Mapping.SequenceEqual(applied))
                    device.Mapping = before;
            }
            finally
            {
                try { if (modeChanged && device.Mode == 2) device.SetMode(oldMode); }
                finally { if (spyStarted && !GHubActive()) device.StopSpy(); }
            }
        }
    }

    internal static byte[] BuildMapping(byte[] original, int mask)
    {
        var mapping = (byte[])original.Clone();
        for (int slot = TriggerInput.FirstG502Slot; slot < TriggerInput.G502SlotCount; slot++)
            if ((mask & (1 << slot)) != 0)
                mapping[slot] = 0;
        return mapping;
    }

    private void Publish(int next, int enabled)
    {
        int newPresses = next & ~physical & enabled;
        int newReleases = delivered & ~(next & enabled);
        physical = next;
        delivered = (delivered | newPresses) & ~newReleases;
        for (int slot = TriggerInput.FirstG502Slot; slot < TriggerInput.G502SlotCount; slot++)
        {
            int bit = 1 << slot;
            if (((newPresses | newReleases) & bit) != 0)
                edges.Enqueue(new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, (newPresses & bit) != 0,
                    button: TriggerInput.FromG502Slot(slot)));
        }
    }

    private static bool GHubActive()
    {
        var processes = Process.GetProcessesByName("lghub_agent");
        foreach (var process in processes)
            process.Dispose();
        return processes.Length != 0;
    }

    public void Dispose()
    {
        stop.Cancel();
        worker.GetAwaiter().GetResult();
        stop.Dispose();
    }
}
