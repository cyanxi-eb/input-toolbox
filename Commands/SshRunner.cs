using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace KeyboardTyper;

// Runs a saved command on a bound server through an interactive SSH session.
internal static class SshRunner
{
    private const int OutputLimit = 65536;

    internal static Task<CommandResult> Execute(ServerProfile server, CommandEntry command, CancellationToken cancellation,
        Action<string>? stream = null) =>
        Task.Run(() =>
        {
            if (cancellation.IsCancellationRequested)
                return new CommandResult { State = "cancelled" };
            try
            {
                using var client = new SshClient(Connect(server));
                client.Connect();
                using var remote = client.CreateCommand(Wrap(command.Script));
                remote.CommandTimeout = TimeSpan.FromSeconds(Math.Max(5, command.TimeoutSeconds));
                var stdout = new ChunkSink(stream);
                var stderr = new ChunkSink(stream);
                // Both channels must be drained while the command runs; Result and Error stay empty otherwise.
                Task task = remote.ExecuteAsync(CancellationToken.None);
                Task outPump = Task.Run(() => Pump(remote.OutputStream, stdout));
                Task errPump = Task.Run(() => Pump(remote.ExtendedOutputStream, stderr));
                bool aborted = false;
                try
                {
                    // Disconnecting does not complete ExecuteAsync (it stays pending forever), so wait in slices and
                    // stop the remote command with a signal request; the pumps keep whatever output arrived.
                    while (!task.Wait(150))
                    {
                        if (!cancellation.IsCancellationRequested)
                            continue;
                        Stop(client, remote);
                        aborted = !task.Wait(5000);
                        break;
                    }
                }
                catch (AggregateException error) when (error.InnerException is not null)
                {
                    // A cancelled signal request ends the task in a cancelled state; keep the output collected so far.
                    if (!cancellation.IsCancellationRequested)
                        throw error.InnerException;
                }
                finally
                {
                    try { Task.WaitAll([outPump, errPump], aborted ? 500 : 3000); }
                    catch (AggregateException) { }
                }
                if (aborted)
                    return new CommandResult
                    {
                        State = "cancelled", Stdout = stdout.Text, Stderr = stderr.Text,
                        Truncated = stdout.Truncated || stderr.Truncated,
                    };
                int status = remote.ExitStatus ?? -1;
                return new CommandResult
                {
                    State = cancellation.IsCancellationRequested ? "cancelled" : status == 0 ? "succeeded" : "failed",
                    ExitCode = status < 0 ? null : status,
                    Stdout = stdout.Text, Stderr = stderr.Text,
                    Truncated = stdout.Truncated || stderr.Truncated,
                };
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                return new CommandResult { State = "cancelled" };
            }
            catch (SshOperationTimeoutException)
            {
                return new CommandResult { State = cancellation.IsCancellationRequested ? "cancelled" : "timed_out", Error = "远程命令执行超时。" };
            }
            catch (SshAuthenticationException)
            {
                return new CommandResult { Error = $"服务器拒绝了 {server.User} 的登录，请检查用户名、密码或 SSH 认证方式。" };
            }
            catch (SshConnectionException error)
            {
                return new CommandResult { Error = $"无法连接服务器：{error.Message}" };
            }
            catch (System.Net.Sockets.SocketException error)
            {
                return new CommandResult { Error = $"无法连接服务器：{error.Message}" };
            }
            catch (Exception error) when (error is SshException or InvalidOperationException or ObjectDisposedException or IOException)
            {
                return new CommandResult { Error = "SSH 会话失败：" + error.Message };
            }
        }, cancellation);

    internal static string? Probe(ServerProfile server, out string output)
    {
        output = "";
        if (server.Validate() is string invalid)
            return invalid;
        try
        {
            using var client = new SshClient(Connect(server));
            client.Connect();
            using var remote = client.CreateCommand("hostname; uname -sr; id -un");
            remote.CommandTimeout = TimeSpan.FromSeconds(20);
            output = remote.Execute() + remote.Error;
            return client.IsConnected ? null : "连接已断开。";
        }
        catch (SshAuthenticationException)
        {
            return "服务器拒绝登录，请检查用户名和密码。";
        }
        catch (SshConnectionException error)
        {
            return "无法连接：" + error.Message;
        }
        catch (SshOperationTimeoutException)
        {
            return "连接超时。";
        }
        catch (System.Net.Sockets.SocketException error)
        {
            return "无法连接：" + error.Message;
        }
        catch (Exception error) when (error is SshException or InvalidOperationException or ObjectDisposedException)
        {
            return "SSH 失败：" + error.Message;
        }
    }

    private static ConnectionInfo Connect(ServerProfile server) => new(server.Host, server.Port, server.User,
        new PasswordAuthenticationMethod(server.User, server.Password))
    {
        Timeout = TimeSpan.FromSeconds(15),
        Encoding = new UTF8Encoding(false),
    };

    // The script is fed through a quoted heredoc so quoting, pipes and newlines survive remote shells.
    private static string Wrap(string script) => "bash -s <<'INPUT_TOOLBOX_END'\n" +
        script.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n') + "\nINPUT_TOOLBOX_END";

    // SSH.NET only reports a cancelled ExecuteAsync when the server is asked to signal the process;
    // a plain Disconnect() leaves the task waiting forever on a closed channel.
    private static void Stop(SshClient client, SshCommand remote)
    {
        try
        {
            remote.CancelAsync(true);
            return;
        }
        catch (Exception error) when (error is SshException or InvalidOperationException or ObjectDisposedException or IOException)
        {
        }
        try { client.Disconnect(); } catch (Exception) { }
    }

    private static void Pump(Stream stream, ChunkSink sink)
    {
        try
        {
            using var reader = new StreamReader(stream, new UTF8Encoding(false));
            var buffer = new char[4096];
            int count;
            while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
                sink.Append(new string(buffer, 0, count));
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or SshException or InvalidOperationException)
        {
            // A timeout or cancellation closes the session; whatever arrived before that is kept.
        }
    }

    private sealed class ChunkSink
    {
        private readonly StringBuilder text = new();
        private readonly Action<string>? stream;

        internal ChunkSink(Action<string>? stream) => this.stream = stream;

        internal bool Truncated { get; private set; }
        internal string Text => text.ToString();

        internal void Append(string chunk)
        {
            stream?.Invoke(chunk);
            int keep = Math.Min(chunk.Length, OutputLimit - text.Length);
            if (keep > 0)
                text.Append(chunk, 0, keep);
            if (keep < chunk.Length)
                Truncated = true;
        }
    }
}
