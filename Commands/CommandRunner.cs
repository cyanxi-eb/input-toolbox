using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace KeyboardTyper;

internal sealed class CommandResult
{
    internal string State { get; set; } = "failed";
    internal string? Error { get; set; }
    internal int? ExitCode { get; set; }
    internal string Stdout { get; set; } = "";
    internal string Stderr { get; set; } = "";
    internal bool Truncated { get; set; }
}

internal static class CommandRunner
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private const int OutputLimit = 65536;

    internal static Task<CommandResult> Execute(CommandEntry command, CancellationToken cancellation,
        ServerProfile? server = null, Action<string>? stream = null) =>
        Task.Run(() => ExecuteCore(command, cancellation, server, stream));

    private static async Task<CommandResult> ExecuteCore(CommandEntry command, CancellationToken cancellation,
        ServerProfile? server, Action<string>? stream)
    {
        if (command.ValidateExecution() is string invalid)
            return new CommandResult { Error = invalid };
        if (command.Driver == CommandDriver.Ssh && server is not null)
            return await SshRunner.Execute(server, command, cancellation, stream).ConfigureAwait(false);
        if (command.Driver == CommandDriver.Ssh && command.ServerId != Guid.Empty)
            return new CommandResult { Error = "绑定的服务器已不存在，请重新选择服务器。" };
        if (cancellation.IsCancellationRequested)
            return new CommandResult { State = "cancelled" };

        string? scriptFile = null;
        try
        {
            var (driver, args, input) = Prepare(command, ref scriptFile);
            using var group = new ProcessGroup();
            var info = new ProcessStartInfo(driver, string.Join(" ", args.Select(QuoteArgument)))
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Utf8, StandardErrorEncoding = Utf8,
            };
            if (command.Driver == CommandDriver.Cmd)
            {
                // cmd parses /c separately from ordinary Windows argv quoting.
                info.Arguments = "/d /s /c \"\"%INPUT_TOOLBOX_SCRIPT%\"\"";
            }
            if (command.Driver is CommandDriver.Cmd or CommandDriver.PowerShell7)
                info.EnvironmentVariables["INPUT_TOOLBOX_SCRIPT"] = scriptFile;
            if (command.Driver == CommandDriver.PostgreSQL)
                info.EnvironmentVariables["PGCLIENTENCODING"] = "UTF8";
            using var process = new Process { StartInfo = info, EnableRaisingEvents = true };
            var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            process.Exited += (_, _) => exited.TrySetResult(true);
            if (!process.Start())
                throw new InvalidOperationException("Process did not start.");
            try
            {
                group.Add(process);
            }
            catch (Win32Exception)
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
                throw;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(command.TimeoutSeconds));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellation);
            using var registration = linked.Token.Register(group.Dispose);
            Task<(string Text, bool Truncated)> stdout = Drain(process.StandardOutput, stream);
            Task<(string Text, bool Truncated)> stderr = Drain(process.StandardError, stream);
            Task send = Supply(process, input);
            if (process.HasExited)
                exited.TrySetResult(true);
            await exited.Task.ConfigureAwait(false);
            group.Dispose();
            await send.ConfigureAwait(false);
            var output = await stdout.ConfigureAwait(false);
            var errors = await stderr.ConfigureAwait(false);
            int exitCode = process.ExitCode;
            return new CommandResult
            {
                State = cancellation.IsCancellationRequested ? "cancelled" : timeout.IsCancellationRequested ? "timed_out" :
                    exitCode == 0 ? "succeeded" : "failed",
                ExitCode = exitCode, Stdout = output.Text, Stderr = errors.Text, Truncated = output.Truncated || errors.Truncated,
            };
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException or
            ArgumentException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new CommandResult
            {
                State = cancellation.IsCancellationRequested ? "cancelled" : "failed",
                Error = error is Win32Exception native ? $"无法启动或管理执行程序（Windows 错误 {native.NativeErrorCode}）。请检查客户端和 PATH。" :
                    "执行失败，请检查客户端、执行设置和文件权限。",
            };
        }
        finally
        {
            if (scriptFile is not null)
            {
                try { File.Delete(scriptFile); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            }
        }
    }

    private static (string Driver, string[] Arguments, string? Input) Prepare(CommandEntry command, ref string? scriptFile)
    {
        string script = command.Script.TrimEnd('\r', '\n');
        string target = command.Destination;
        switch (command.Driver)
        {
            case CommandDriver.PowerShell7:
                scriptFile = LocalScript(".ps1");
                File.WriteAllText(scriptFile, script + "\r\n", Utf8);
                return ("pwsh.exe", ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
                    "[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false); " +
                    "$OutputEncoding = [Console]::OutputEncoding; & $env:INPUT_TOOLBOX_SCRIPT; $success = $?; " +
                    "if ($LASTEXITCODE) { exit $LASTEXITCODE }; if ($success) { exit 0 }; exit 1"], null);
            case CommandDriver.Cmd:
                scriptFile = LocalScript(".cmd");
                File.WriteAllText(scriptFile, "@echo off\r\n@chcp 65001 >nul\r\n" +
                    script.Replace("\r\n", "\n").Replace("\n", "\r\n") + "\r\n@exit /b %errorlevel%\r\n", Utf8);
                return (SystemExecutable("cmd.exe"), [], null);
            case CommandDriver.Wsl:
                return (SystemExecutable("wsl.exe"), target.Length == 0 ? ["--exec", "bash", "-s"] :
                    ["--distribution", target, "--exec", "bash", "-s"], UnixLines(script));
            case CommandDriver.Ssh:
                return ("ssh.exe", ["-o", "BatchMode=yes", "-T", target, "bash", "-s"], UnixLines(script));
            case CommandDriver.SQLite:
                return ("sqlite3.exe", ["-batch", "-bail", "-ifexists", target], UnixLines(script));
            case CommandDriver.PostgreSQL:
                return ("psql.exe", ["-X", "-w", "--set=ON_ERROR_STOP=1", "--dbname=" + target], UnixLines(script));
            case CommandDriver.SqlServer:
                scriptFile = LocalScript(".sql");
                File.WriteAllText(scriptFile, script + "\r\n", Utf8);
                return ("sqlcmd.exe", ["-E", "-S", target, "-b", "-r", "1", "-f", "65001", "-i", scriptFile], null);
            default:
                throw new InvalidOperationException("Invalid command driver.");
        }
    }

    private static string LocalScript(string extension) =>
        Path.Combine(Path.GetTempPath(), "InputToolbox-" + Guid.NewGuid().ToString("N") + extension);

    private static string SystemExecutable(string file) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), file);

    private static string UnixLines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n') + "\n";

    internal static string QuoteArgument(string argument)
    {
        if (argument.Length > 0 && !argument.Any(character => char.IsWhiteSpace(character) || character == '"'))
            return argument;

        return "\"" + Regex.Replace(argument, @"(\\*)""|(\\+)$", match =>
            match.Groups[1].Success ? new string('\\', match.Groups[1].Length * 2 + 1) + "\"" :
            new string('\\', match.Groups[2].Length * 2)) + "\"";
    }

    private static async Task Supply(Process process, string? input)
    {
        try
        {
            using var stream = process.StandardInput.BaseStream;
            if (input is not null)
            {
                byte[] data = Utf8.GetBytes(input);
                await stream.WriteAsync(data, 0, data.Length).ConfigureAwait(false);
            }
        }
        catch (IOException) { } // A client may finish before reading all input.
    }

    private static async Task<(string Text, bool Truncated)> Drain(TextReader reader, Action<string>? stream)
    {
        var buffer = new char[4096];
        var text = new StringBuilder();
        bool truncated = false;
        int count;
        while ((count = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) != 0)
        {
            stream?.Invoke(new string(buffer, 0, count));
            int keep = Math.Min(count, OutputLimit - text.Length);
            text.Append(buffer, 0, keep);
            truncated |= keep < count;
        }
        return (text.ToString(), truncated);
    }
}
