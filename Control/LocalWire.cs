using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace KeyboardTyper;

internal static class LocalWire
{
    internal const int MaxFrame = 1_000_000;
    internal static readonly UTF8Encoding Utf8 = new(false, true);
    internal static readonly string PipeName = GetPipeName();

    internal static string Encode(object value, int limit = MaxFrame) =>
        new JavaScriptSerializer { MaxJsonLength = limit, RecursionLimit = 80 }.Serialize(value);

    internal static Dictionary<string, object?> Decode(string json) =>
        new JavaScriptSerializer { MaxJsonLength = MaxFrame, RecursionLimit = 80 }.DeserializeObject(json) as
            Dictionary<string, object?> ?? throw new FormatException("Expected a JSON object.");

    internal static string GetText(IReadOnlyDictionary<string, object?> data, string key) =>
        data.TryGetValue(key, out var value) && value is string text ? text : "";

    internal static Dictionary<string, object?> GetObject(IReadOnlyDictionary<string, object?> data, string key) =>
        data.TryGetValue(key, out var item) && item is Dictionary<string, object?> value ? value : new();

    internal static object Success(object? data = null) => new { ok = true, data };
    internal static object Failure(string code, string message) => new { ok = false, error = new { code, message } };

    internal static Dictionary<string, object?> Call(object request)
    {
        using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut);
        pipe.Connect(1600);
        using var deadline = new Timer(_ => pipe.Dispose(), null, 8000, Timeout.Infinite);
        Write(pipe, request);
        return Read(pipe);
    }

    internal static void Write(Stream stream, object value)
    {
        byte[] bytes = Utf8.GetBytes(Encode(value));
        if (bytes.Length > MaxFrame)
            throw new FormatException("JSON frame is too large.");
        using var writer = new BinaryWriter(stream, Utf8, true);
        writer.Write(bytes.Length);
        writer.Write(bytes);
        writer.Flush();
    }

    internal static Dictionary<string, object?> Read(Stream stream)
    {
        using var input = new BinaryReader(stream, Utf8, true);
        int count = input.ReadInt32();
        if (count is < 1 or > MaxFrame)
            throw new FormatException("Invalid JSON frame length.");
        byte[] bytes = input.ReadBytes(count);
        if (bytes.Length != count)
            throw new EndOfStreamException();
        return Decode(Utf8.GetString(bytes));
    }

    private static string GetPipeName()
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        return $"InputToolbox.Control.v1.{identity.User?.Value}.{process.SessionId}";
    }
}

internal sealed class LocalControlServer : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly Task listener;

    internal LocalControlServer(Func<Dictionary<string, object?>, CancellationToken, Task<object>> dispatch)
    {
        CancellationToken token = stop.Token;
        listener = Task.Run(() => Listen(dispatch, token));
    }

    private static void Listen(Func<Dictionary<string, object?>, CancellationToken, Task<object>> dispatch,
        CancellationToken stop)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new InvalidOperationException("Missing user SID.");
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(owner, PipeAccessRights.FullControl, AccessControlType.Allow));

        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(LocalWire.PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
                using var shutdown = stop.Register(pipe.Dispose);
                pipe.WaitForConnectionAsync(stop).GetAwaiter().GetResult();
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
                deadline.CancelAfter(TimeSpan.FromSeconds(6));
                using var close = deadline.Token.Register(pipe.Dispose);
                object response;
                try
                {
                    response = dispatch(LocalWire.Read(pipe), deadline.Token).GetAwaiter().GetResult();
                }
                catch (Exception error) when (error is FormatException or ArgumentException or InvalidOperationException)
                {
                    response = LocalWire.Failure("invalid_request", "请求格式无效。");
                }
                if (!deadline.IsCancellationRequested)
                    LocalWire.Write(pipe, response);
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException or
                OperationCanceledException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                if (!stop.IsCancellationRequested)
                    stop.WaitHandle.WaitOne(100);
            }
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        _ = listener.ContinueWith(task => { _ = task.Exception; stop.Dispose(); }, TaskScheduler.Default);
    }
}
