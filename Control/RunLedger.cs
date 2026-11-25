using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace KeyboardTyper;

internal sealed class WorkbenchRun
{
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    internal Guid Id { get; } = Guid.NewGuid();
    internal string Name { get; }
    internal string Kind { get; }
    internal bool ProgramVisible { get; }
    internal string State { get; private set; } = "running";
    internal string? Message { get; private set; }
    internal CommandResult? Output { get; private set; }
    internal DateTime Started { get; } = DateTime.UtcNow;
    internal Action? Cancel { get; set; }
    internal bool Active => State is "running" or "cancelling";

    internal WorkbenchRun(string name, string kind, bool programVisible)
    {
        Name = name;
        Kind = kind;
        ProgramVisible = programVisible;
    }

    internal void Complete(string state, string? message, CommandResult? output = null)
    {
        elapsed.Stop();
        State = state;
        Message = message;
        Output = output;
        Cancel = null;
    }

    internal void RequestCancel()
    {
        if (State == "running" && Cancel is Action action)
        {
            State = "cancelling";
            action();
        }
    }

    internal object ToWire() => new
    {
        runId = Id.ToString("D"), name = Name, kind = Kind, state = State, message = Message,
        startedUtc = Started.ToString("O"), elapsedMs = elapsed.ElapsedMilliseconds, exitCode = Output?.ExitCode,
        stdout = Output?.Stdout, stderr = Output?.Stderr, truncated = Output?.Truncated ?? false,
    };
}

// The host invokes the ledger on the WinForms thread, including async completion callbacks.
internal sealed class RunLedger : IDisposable
{
    private readonly List<WorkbenchRun> runs = [];
    internal event Action<WorkbenchRun>? Changed;
    internal Func<Guid, ServerProfile?>? Servers { get; set; }
    internal bool CommandsBusy => runs.Count(run => run.Active && run.Kind == "command") >= 4;

    internal WorkbenchRun Add(string name, string kind, bool programVisible)
    {
        if (runs.Count >= 40)
            runs.RemoveAt(runs.FindIndex(run => !run.Active));
        var run = new WorkbenchRun(name, kind, programVisible);
        runs.Add(run);
        return run;
    }

    internal WorkbenchRun? Find(Guid id) => runs.Find(run => run.Id == id && run.ProgramVisible);

    internal async void StartCommand(CommandEntry command, WorkbenchRun run)
    {
        using var cancel = new CancellationTokenSource();
        run.Cancel = cancel.Cancel;
        Changed?.Invoke(run);
        ServerProfile? server = null;
        if (command.ServerId != Guid.Empty)
        {
            server = Servers?.Invoke(command.ServerId);
            if (server is null)
            {
                run.Complete("failed", "找不到命令绑定的服务器，请在命令工作台重新选择。");
                Changed?.Invoke(run);
                return;
            }
        }
        var result = await CommandRunner.Execute(command, cancel.Token, server);
        run.Complete(result.State, result.Error, result);
        Changed?.Invoke(run);
    }

    public void Dispose()
    {
        foreach (var run in runs)
            run.RequestCancel();
    }
}
