using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace KeyboardTyper.Cli;

internal static class McpServer
{
    private const string ProtocolVersion = "2025-11-25";
    private static readonly Tool[] Tools =
    [
        new("toolbox_list", "list", "List saved commands and macros, including their IDs and program permissions."),
        new("toolbox_validate", "validate", "Validate a portable macro or scheme JSON document without importing it.",
            ("kind", true, new { type = "string", @enum = new[] { "macro", "scheme" } }),
            ("code", true, new { type = "string" })),
        new("toolbox_preview", "preview", "Render a saved and program-enabled command without entering or executing it.",
            ("id", true, new { type = "string", format = "uuid" }),
            ("values", false, new { type = "object", additionalProperties = new { type = "string" } })),
        new("toolbox_run", "run", "Run a saved, program-enabled fixed command or desktop macro. Returns a run ID.",
            ("kind", true, new { type = "string", @enum = new[] { "command", "macro" } }),
            ("id", true, new { type = "string", format = "uuid" })),
        new("toolbox_status", "status", "Check the state, exit code and available output of a program run.",
            ("id", true, new { type = "string", format = "uuid" })),
        new("toolbox_cancel", "cancel", "Request cancellation of an active program run.",
            ("id", true, new { type = "string", format = "uuid" })),
    ];

    internal static void Serve(TextReader input, TextWriter output, Func<object, Dictionary<string, object?>> request)
    {
        string? line;
        while ((line = input.ReadLine()) is not null)
        {
            var response = Reply(line, request);
            if (response is not null)
                output.WriteLine(LocalWire.Encode(response, LocalWire.MaxFrame * 3));
        }
    }

    private static object? Reply(string line, Func<object, Dictionary<string, object?>> request)
    {
        Dictionary<string, object?> message;
        try
        {
            message = LocalWire.Decode(line);
        }
        catch (Exception error) when (error is ArgumentException or FormatException or InvalidOperationException)
        {
            return Error(null, -32700, "Invalid JSON.");
        }
        string method = LocalWire.GetText(message, "method");
        bool hasId = message.TryGetValue("id", out object? id);
        if (method.Length == 0 || LocalWire.GetText(message, "jsonrpc") != "2.0")
            return Error(id, -32600, "Invalid request.");
        if (!hasId)
            return null;

        var parameters = LocalWire.GetObject(message, "params");
        switch (method)
        {
            case "initialize":
                string offered = LocalWire.GetText(parameters, "protocolVersion");
                return Result(id, new
                {
                    protocolVersion = offered is "2025-06-18" or "2025-03-26" or "2024-11-05" ? offered : ProtocolVersion,
                    capabilities = new { tools = new { listChanged = false } },
                    serverInfo = new { name = "input-toolbox", version = "0.4.0" },
                });
            case "ping":
                return Result(id, new Dictionary<string, object>());
            case "tools/list":
                return Result(id, new { tools = Tools.Select(tool => tool.Describe()).ToArray() });
            case "tools/call":
                var tool = Tools.FirstOrDefault(item => item.Name == LocalWire.GetText(parameters, "name"));
                var arguments = LocalWire.GetObject(parameters, "arguments");
                if (tool is null || !tool.Accepts(arguments))
                    return Error(id, -32602, "Unknown tool or invalid tool arguments.");
                arguments.Add("op", tool.Operation);
                var reply = request(arguments);
                return Result(id, new
                {
                    content = new[] { new { type = "text", text = LocalWire.Encode(reply) } },
                    structuredContent = reply,
                    isError = !reply.TryGetValue("ok", out object? ok) || ok is not true,
                });
            default:
                return Error(id, -32601, "Method not found.");
        }
    }

    private static object Result(object? id, object result) => new { jsonrpc = "2.0", id, result };
    private static object Error(object? id, int code, string message) => new { jsonrpc = "2.0", id, error = new { code, message } };

    private sealed class Tool
    {
        internal string Name { get; }
        internal string Operation { get; }
        private readonly string description;
        private readonly (string Key, bool Required, object Schema)[] fields;

        internal Tool(string name, string operation, string description, params (string, bool, object)[] fields)
        {
            Name = name;
            Operation = operation;
            this.description = description;
            this.fields = fields;
        }

        internal object Describe() => new
        {
            name = Name, description,
            inputSchema = new
            {
                type = "object", properties = fields.ToDictionary(field => field.Key, field => field.Schema),
                required = fields.Where(field => field.Required).Select(field => field.Key).ToArray(), additionalProperties = false,
            },
        };

        internal bool Accepts(Dictionary<string, object?> input) => input.Keys.All(key => fields.Any(field => field.Key == key)) &&
            fields.All(field => !input.TryGetValue(field.Key, out var value) ? !field.Required :
                field.Key == "values" ? value is Dictionary<string, object?> : value is string);
    }
}
