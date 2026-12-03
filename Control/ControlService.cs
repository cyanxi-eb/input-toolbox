using System;
using System.Collections.Generic;
using System.Linq;

namespace KeyboardTyper;

internal sealed class ControlService(Func<IReadOnlyList<CommandEntry>> commands,
    Func<IReadOnlyList<MacroScheme>> schemes, RunLedger ledger, Func<MacroRecipe, WorkbenchRun> startMacro)
{
    internal object Dispatch(Dictionary<string, object?> request)
    {
        try
        {
            return LocalWire.Success(LocalWire.GetText(request, "op") switch
            {
                "list" => List(),
                "validate" => Validate(request),
                "preview" => Preview(request),
                "run" => Run(request).ToWire(),
                "status" => Lookup(request, false).ToWire(),
                "cancel" => Lookup(request, true).ToWire(),
                _ => throw new ControlError("unknown_operation", "未知的控制操作。"),
            });
        }
        catch (ControlError error)
        {
            return LocalWire.Failure(error.Code, error.Message);
        }
        catch (FormatException error)
        {
            return LocalWire.Failure("validation_failed", error.Message);
        }
    }

    private object List() => new
    {
        version = 1,
        commands = commands().Select(entry => new
        {
            id = entry.Id, name = entry.Name, driver = entry.Driver.ToString(), parameters = entry.Parameters,
            allowProgram = entry.AllowProgram, executable = entry.Driver != CommandDriver.FillOnly && entry.Parameters.Length == 0,
        }).ToArray(),
        macros = schemes().SelectMany(scheme => scheme.Macros.Select(macro => new
        {
            id = macro.Id, name = macro.Name, scheme = scheme.Name, allowProgram = macro.AllowProgram,
            steps = macro.Steps.Count, needsForeground = MacroRuntimeManager.NeedsInitialTarget(macro),
        })).ToArray(),
    };

    private static object Validate(IReadOnlyDictionary<string, object?> request)
    {
        string source = LocalWire.GetText(request, "code");
        return LocalWire.GetText(request, "kind") switch
        {
            "macro" => MacroSummary(MacroCode.ReadMacro(source)),
            "scheme" => SchemeSummary(MacroCode.ReadScheme(source)),
            _ => throw new ControlError("invalid_argument", "校验类型需要是 macro 或 scheme。"),
        };
    }

    private static object MacroSummary(MacroRecipe recipe) => new { valid = true, name = recipe.Name, steps = recipe.Steps.Count };
    private static object SchemeSummary(MacroScheme scheme) => new { valid = true, name = scheme.Name, macros = scheme.Macros.Count };

    private object Preview(IReadOnlyDictionary<string, object?> request)
    {
        var command = GetCommand(Id(request));
        var variables = LocalWire.GetObject(request, "values").ToDictionary(pair => pair.Key, pair =>
            pair.Value as string ?? throw new FormatException("预览参数必须是字符串。"), StringComparer.Ordinal);
        return new { id = command.Id, name = command.Name, text = command.Render(variables) };
    }

    private WorkbenchRun Run(IReadOnlyDictionary<string, object?> request)
    {
        Guid id = Id(request);
        switch (LocalWire.GetText(request, "kind"))
        {
            case "command":
                var command = GetCommand(id);
                return StartCommand(command, true);
            case "macro":
                var macro = schemes().SelectMany(scheme => scheme.Macros).FirstOrDefault(entry => entry.Id == id)
                    ?? throw new ControlError("not_found", "找不到已保存的宏。");
                if (!macro.AllowProgram)
                    throw new ControlError("permission_denied", "这个宏还未允许本机程序运行。");
                return startMacro(macro);
            default:
                throw new ControlError("invalid_argument", "运行类型需要是 command 或 macro。");
        }
    }

    internal WorkbenchRun StartCommand(CommandEntry entry, bool programVisible)
    {
        if (entry.ValidateExecution() is string error)
            throw new ControlError("validation_failed", error);
        if (ledger.CommandsBusy)
            throw new ControlError("busy", "已有四条命令在运行。");
        var run = ledger.Add(entry.Name, "command", programVisible);
        ledger.StartCommand(entry, run);
        return run;
    }

    private WorkbenchRun Lookup(IReadOnlyDictionary<string, object?> request, bool cancel)
    {
        var run = ledger.Find(Id(request)) ?? throw new ControlError("not_found", "当前会话找不到这个运行记录。");
        if (cancel)
            run.RequestCancel();
        return run;
    }

    private CommandEntry GetCommand(Guid id)
    {
        var command = commands().FirstOrDefault(entry => entry.Id == id)
            ?? throw new ControlError("not_found", "找不到已保存的命令。");
        if (!command.AllowProgram)
            throw new ControlError("permission_denied", "这个命令还未允许本机程序调用。");
        return command;
    }

    private static Guid Id(IReadOnlyDictionary<string, object?> request) =>
        Guid.TryParseExact(LocalWire.GetText(request, "id"), "D", out Guid id) && id != Guid.Empty ? id :
            throw new ControlError("invalid_argument", "需要一个完整的 UUID。");
}

internal sealed class ControlError(string code, string message) : Exception(message)
{
    internal string Code { get; } = code;
}
