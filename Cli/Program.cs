using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace KeyboardTyper.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        using var output = new StreamWriter(Console.OpenStandardOutput(), LocalWire.Utf8) { AutoFlush = true };
        if (args.Length == 1 && args[0] == "mcp")
        {
            using var input = new StreamReader(Console.OpenStandardInput(), LocalWire.Utf8);
            McpServer.Serve(input, output, Request);
            return 0;
        }
        if (args.Length == 0 || args.Length == 1 && args[0] is "help" or "--help")
        {
            output.WriteLine("InputToolbox.Cli.exe list | validate <macro|scheme> <file.json> | preview <id> [key=value...]");
            output.WriteLine("InputToolbox.Cli.exe run <command|macro> <id> [--wait] | status <run-id> | cancel <run-id> | mcp");
            return 0;
        }
        try
        {
            var request = Parse(args);
            var result = Request(request);
            if (args[0] == "run" && args.Length == 4 && result.TryGetValue("ok", out object? ok) && ok is true)
            {
                string id = LocalWire.GetText(LocalWire.GetObject(result, "data"), "runId");
                while (LocalWire.GetText(LocalWire.GetObject(result, "data"), "state") is "running" or "cancelling")
                {
                    Thread.Sleep(200);
                    result = Request(new { op = "status", id });
                }
            }
            output.WriteLine(LocalWire.Encode(result));
            if (!result.TryGetValue("ok", out object? success) || success is not true)
                return 1;
            string state = LocalWire.GetText(LocalWire.GetObject(result, "data"), "state");
            return state is "failed" or "cancelled" or "timed_out" ? 1 : 0;
        }
        catch (Exception error) when (error is ArgumentException or FormatException or IOException or UnauthorizedAccessException)
        {
            output.WriteLine(LocalWire.Encode(LocalWire.Failure("invalid_argument", error.Message)));
            return 2;
        }
    }

    private static object Parse(string[] args)
    {
        string op = args[0];
        return op switch
        {
            "list" when args.Length == 1 => new { op },
            "validate" when args.Length == 3 => new { op, kind = args[1], code = ReadCode(args[2]) },
            "preview" when args.Length >= 2 => new { op, id = args[1], values = ReadVariables(args.Skip(2)) },
            "run" when args.Length == 3 || args.Length == 4 && args[3] == "--wait" => new { op, kind = args[1], id = args[2] },
            "status" or "cancel" when args.Length == 2 => new { op, id = args[1] },
            _ => throw new ArgumentException("Invalid command or arguments. See --help."),
        };
    }

    private static string ReadCode(string path) => new FileInfo(path).Length <= LocalWire.MaxFrame
        ? File.ReadAllText(path) : throw new FormatException("JSON input is too large.");

    private static Dictionary<string, string> ReadVariables(IEnumerable<string> arguments)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string argument in arguments)
        {
            int equals = argument.IndexOf('=');
            if (equals <= 0)
                throw new FormatException("Preview values use key=value.");
            values.Add(argument.Substring(0, equals), argument.Substring(equals + 1));
        }
        return values;
    }

    private static Dictionary<string, object?> Request(object request)
    {
        try
        {
            return LocalWire.Call(request);
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException or ObjectDisposedException)
        {
            return LocalWire.Decode(LocalWire.Encode(LocalWire.Failure("host_unavailable",
                "请打开输入工具箱，并在命令工作台启用本机 CLI / MCP。")));
        }
        catch (Exception error) when (error is FormatException or ArgumentException or InvalidOperationException)
        {
            return LocalWire.Decode(LocalWire.Encode(LocalWire.Failure("invalid_message", "本机接口消息格式或大小超限。")));
        }
    }
}
