using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;

namespace KeyboardTyper;

/// <summary>
/// Keeps a single dedicated thread for every SetThreadExecutionState call. The API is
/// per-thread, so acquiring on the scheduler thread and releasing on the UI thread would
/// never clear the previous request. All calls are serialized onto <see cref="Worker"/>.
/// </summary>
internal static class PowerGuard
{
    private const uint Continuous = 0x80000000;
    private const uint SystemRequired = 0x00000001;
    private const uint DisplayRequired = 0x00000002;
    private const int CallTimeoutMs = 2000;
    private static readonly object Gate = new();
    private static readonly BlockingCollection<Action> Work = new();
    private static readonly Thread Worker;
    private static int count;
    private static int workerThreadId;
    private static int lastThreadId;

    static PowerGuard()
    {
        Worker = new Thread(Loop) { IsBackground = true, Name = "PowerGuard" };
        // Do not wait here: the worker touches this type's statics, and a static
        // constructor that waits for another thread deadlocks on type initialization.
        Worker.Start();
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            ReleaseAll();
            Work.CompleteAdding();
        };
    }

    internal static int Count { get { lock (Gate) return count; } }

    /// <summary>Managed id of the dedicated thread that owns every execution-state request.</summary>
    internal static int WorkerThreadId => Volatile.Read(ref workerThreadId);

    /// <summary>Managed id of the thread that executed the most recent request.</summary>
    internal static int LastThreadId => Volatile.Read(ref lastThreadId);

    internal static void Acquire(bool keepScreenOn) =>
        Run(() =>
        {
            lock (Gate)
            {
                count++;
                SetThreadExecutionState(Continuous | SystemRequired | (keepScreenOn ? DisplayRequired : 0));
            }
        });

    internal static void Release() =>
        Run(() =>
        {
            lock (Gate)
            {
                if (count == 0)
                    return;
                if (--count == 0)
                    SetThreadExecutionState(Continuous);
            }
        });

    internal static void ReleaseAll() =>
        Run(() =>
        {
            lock (Gate)
            {
                count = 0;
                SetThreadExecutionState(Continuous);
            }
        });

    private static void Loop()
    {
        Volatile.Write(ref workerThreadId, Thread.CurrentThread.ManagedThreadId);
        foreach (var action in Work.GetConsumingEnumerable())
        {
            Volatile.Write(ref lastThreadId, Thread.CurrentThread.ManagedThreadId);
            try
            {
                action();
            }
            catch (Exception)
            {
                // A single failed power request must not kill the thread that owns all of them.
            }
        }
    }

    private static void Run(Action action)
    {
        if (Thread.CurrentThread.ManagedThreadId == WorkerThreadId)
        {
            action();
            return;
        }

        using var done = new ManualResetEventSlim(false);
        try
        {
            Work.Add(() =>
            {
                try
                {
                    action();
                }
                finally
                {
                    done.Set();
                }
            });
        }
        catch (InvalidOperationException)
        {
            // The process is exiting and the queue is already closed; nothing left to guard.
            return;
        }
        done.Wait(CallTimeoutMs);
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
