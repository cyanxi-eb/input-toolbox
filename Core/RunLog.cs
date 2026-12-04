using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace KeyboardTyper;

internal static class RunLog
{
    internal const int RecentLimit = 100;
    private const int MaxFileBytes = 2_000_000;
    private static readonly ConcurrentQueue<(DateTime When, string Line)> Queue = new();
    private static readonly List<string> Recent = [];
    private static readonly object Gate = new();
    private static int worker;
    private static int dropped;

    internal static IReadOnlyList<string> RecentLines
    {
        get { lock (Gate) return Recent.ToArray(); }
    }

    internal static void Write(string eventName, string detail)
    {
        DateTime now = DateTime.Now;
        detail = detail.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ");
        lock (Gate)
        {
            while (Recent.Count >= RecentLimit)
                Recent.RemoveAt(0);
            Recent.Add($"{now:yyyy-MM-dd HH:mm:ss.fff}	{eventName}	{detail}");
        }
        if (!AppSettings.Current.ActionLog)
            return;
        if (Queue.Count >= 1000)
        {
            Interlocked.Exchange(ref dropped, 1);
            return;
        }
        Queue.Enqueue((now, $"{now:O}	{eventName}	{detail}"));
        StartWorker();
    }

    private static void StartWorker()
    {
        if (Interlocked.Exchange(ref worker, 1) == 1)
            return;
        _ = Task.Run(Flush);
    }

    private static void Flush()
    {
        try
        {
            while (Queue.TryDequeue(out var item))
                Append(item.When, item.Line);
            if (Interlocked.Exchange(ref dropped, 0) != 0)
            {
                DateTime now = DateTime.Now;
                Append(now, $"{now:O}	日志积压	队列超过 1000 条，部分事件被丢弃。");
            }
        }
        catch (Exception error) when (MacroLibrary.IsStorageError(error))
        {
        }
        finally
        {
            Interlocked.Exchange(ref worker, 0);
            if (!Queue.IsEmpty || Volatile.Read(ref dropped) != 0)
                StartWorker();
        }
    }

    private static string DirectoryPath => Path.Combine(AppSettings.DataDirectory, "logs");

    private static void Append(DateTime when, string line)
    {
        if (!AppSettings.Current.ActionLog)
            return;
        string directory = DirectoryPath;
        Directory.CreateDirectory(directory);
        string date = $"run-{when:yyyyMMdd}";
        string payload = line + Environment.NewLine;
        int bytes = Encoding.UTF8.GetByteCount(payload);
        for (int part = 1; ; part++)
        {
            string path = Path.Combine(directory, part == 1 ? date + ".log" : $"{date}-{part}.log");
            if (File.Exists(path) && new FileInfo(path).Length + bytes > MaxFileBytes)
                continue;
            File.AppendAllText(path, payload);
            return;
        }
    }

    internal static bool WaitForWrites(int milliseconds) =>
        SpinWait.SpinUntil(() => Queue.IsEmpty && Volatile.Read(ref worker) == 0, milliseconds);

    internal static void Cleanup()
    {
        try
        {
            string directory = DirectoryPath;
            if (!Directory.Exists(directory))
                return;
            foreach (string path in Directory.EnumerateFiles(directory, "run-*.log"))
                if (File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddDays(-14))
                    File.Delete(path);
        }
        catch (Exception error) when (MacroLibrary.IsStorageError(error))
        {
        }
    }
}
