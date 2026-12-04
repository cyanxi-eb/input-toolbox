using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Threading;

namespace KeyboardTyper;

internal sealed class MacroScheduler : IDisposable
{
    private readonly AutoResetEvent wake = new(false);
    private readonly Thread thread;
    private readonly Func<int> nextWait;
    private readonly object requestGate = new();
    private readonly ConcurrentQueue<Action> requests = new();
    private volatile bool running = true;

    internal event Action? Tick;
    internal event Action<Exception>? TickFailed;

    internal MacroScheduler(Func<int> nextWait)
    {
        this.nextWait = nextWait;
        thread = new Thread(Loop) { IsBackground = true, Name = "MacroScheduler" };
    }

    internal void Start() => thread.Start();
    internal void Wake() => wake.Set();
    internal bool Joined { get; private set; }

    internal T Invoke<T>(Func<T> work, TimeSpan? timeout = null)
    {
        if (Thread.CurrentThread == thread)
            return work();
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (requestGate)
        {
            if (!running)
                throw new ObjectDisposedException(nameof(MacroScheduler));
            requests.Enqueue(() =>
            {
                if (completion.Task.IsCanceled)
                    return;
                try { completion.TrySetResult(work()); }
                catch (Exception error) { completion.TrySetException(error); }
            });
            Wake();
        }
        var limit = timeout ?? TimeSpan.FromSeconds(5);
        if (!((IAsyncResult)completion.Task).AsyncWaitHandle.WaitOne(limit) &&
            completion.TrySetCanceled())
            throw new TimeoutException($"调度线程在 {limit.TotalMilliseconds:0} 毫秒内没有响应。");
        return completion.Task.GetAwaiter().GetResult();
    }

    private void RunRequests()
    {
        while (requests.TryDequeue(out var request))
            request();
    }

    private void Loop()
    {
        bool periodChanged = TimeBeginPeriod(1) == 0;
        try
        {
            while (running)
            {
                RunRequests();
                if (!running)
                    break;
                int wait = nextWait();
                if (wait < 0)
                {
                    wake.WaitOne();
                    continue;
                }
                try { Tick?.Invoke(); }
                catch (Exception error) { TickFailed?.Invoke(error); }
                if (!running)
                    break;
                wake.WaitOne(Math.Min(Math.Max(1, wait), 50));
            }
        }
        finally
        {
            running = false;
            RunRequests();
            if (periodChanged)
                TimeEndPeriod(1);
            wake.Dispose();
        }
    }

    public void Dispose()
    {
        lock (requestGate)
        {
            if (!running)
                return;
            running = false;
            try { Wake(); }
            catch (ObjectDisposedException) { }
        }
        if (Thread.CurrentThread != thread)
            Joined = thread.Join(2000);
    }

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint period);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint period);
}
