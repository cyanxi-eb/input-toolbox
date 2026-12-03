using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace KeyboardTyper;

internal static class RunLog
{
    private static readonly ConcurrentQueue<string> Queue = new();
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
        lock (Gate)
        {
            while (Recent.Count >= 100)
                Recent.RemoveAt(0);
            Recent.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}	{eventName}	{detail}");
        }
        if (Queue.Count >= 1000)
        {
            Interlocked.Exchange(ref dropped, 1);
            return;
        }
        Queue.Enqueue($"{DateTime.Now:O}	{eventName}	{detail}");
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
            while (Queue.TryDequeue(out var line))
            {
                if (!AppSettings.Current.ActionLog)
                    continue;
                string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "KeyboardTyper", "logs");
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, $"run-{DateTime.Now:yyyyMMdd}.log");
                if (File.Exists(path) && new FileInfo(path).Length > 2_000_000)
                    path = Path.Combine(directory, $"run-{DateTime.Now:yyyyMMdd}-2.log");
                File.AppendAllText(path, line + Environment.NewLine);
            }
            if (Interlocked.Exchange(ref dropped, 0) != 0)
                File.AppendAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "KeyboardTyper", "logs", $"run-{DateTime.Now:yyyyMMdd}.log"),
                    $"{DateTime.Now:O}	日志积压	队列超过 1000 条，部分事件被丢弃。{Environment.NewLine}");
        }
        catch (Exception error) when (MacroLibrary.IsStorageError(error))
        {
        }
        finally
        {
            Interlocked.Exchange(ref worker, 0);
            if (!Queue.IsEmpty)
                StartWorker();
        }
    }

    internal static void Cleanup()
    {
        try
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KeyboardTyper", "logs");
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
