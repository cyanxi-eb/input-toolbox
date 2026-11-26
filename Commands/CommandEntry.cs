using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;

namespace KeyboardTyper;

internal enum CommandDriver { FillOnly, PowerShell7, Cmd, Wsl, Ssh, SQLite, PostgreSQL, SqlServer }

[DataContract]
internal sealed class CommandEntry
{
    private static readonly Regex Placeholder = new(@"\{\{([A-Za-z_][A-Za-z0-9_]{0,39})\}\}", RegexOptions.CultureInvariant);

    [DataMember] internal Guid Id { get; set; } = Guid.NewGuid();
    [DataMember] internal string Name { get; set; } = "";
    [DataMember] internal string Script { get; set; } = "";
    [DataMember] internal CommandDriver Driver { get; set; }
    [DataMember] internal string Destination { get; set; } = "";
    [DataMember] internal int TimeoutSeconds { get; set; } = 30;
    [DataMember] internal bool AllowProgram { get; set; }
    [DataMember] internal Guid ServerId { get; set; }
    [DataMember(EmitDefaultValue = false)] internal bool Favorite { get; set; }
    [DataMember(EmitDefaultValue = false)] internal DateTime? LastUsedUtc { get; set; }

    public override string ToString() => Name;
    internal string[] Parameters => Placeholder.Matches(Script).Cast<Match>()
        .Select(match => match.Groups[1].Value).Distinct(StringComparer.Ordinal).ToArray();

    internal string? Validate()
    {
        if (Id == Guid.Empty || string.IsNullOrWhiteSpace(Name) || Name.Length > 100)
            return "命令名称需要 1–100 个字符。";
        if (string.IsNullOrWhiteSpace(Script) || Script.Length > 32000 || Script.IndexOf('\0') >= 0)
            return "请输入 1–32000 个字符的命令。";
        if (Parameters.Length > 32)
            return "一个片段最多支持 32 个不同的变量。";
        if (!Enum.IsDefined(typeof(CommandDriver), Driver) || TimeoutSeconds is < 1 or > 600 ||
            Destination is null || Destination.Length > 1024 || Destination.Any(char.IsControl))
            return "执行方式、目标或超时设置无效。";
        return null;
    }

    internal string? ValidateExecution()
    {
        if (Validate() is string problem)
            return problem;
        if (Driver == CommandDriver.FillOnly)
            return "此片段用于填入窗口。请选择执行方式后再直接执行。";
        if (Parameters.Length != 0)
            return "含 {{变量}} 的片段用于预览和填入。直接执行请保存一条固定命令。";
        if (Driver == CommandDriver.SQLite && (!MacroStep.IsLocalPath(Destination) || !File.Exists(Destination)))
            return "SQLite 执行需要已有的本地数据库文件。";
        if (Driver is CommandDriver.PostgreSQL or CommandDriver.SqlServer && string.IsNullOrWhiteSpace(Destination))
            return "请输入数据库连接目标。";
        if (ServerId != Guid.Empty && Driver != CommandDriver.Ssh)
            return "绑定服务器后执行方式需要是 SSH。";
        if (Driver == CommandDriver.Ssh && ServerId == Guid.Empty &&
            !Regex.IsMatch(Destination, @"\A[A-Za-z0-9][A-Za-z0-9@_.-]{0,254}\z"))
            return "SSH 目标需要主机名或已配置的 SSH 别名。";
        if (Driver == CommandDriver.Wsl && Destination.StartsWith("-", StringComparison.Ordinal))
            return "WSL 发行版名称不能以短横线开头。";
        return null;
    }

    internal string Render(IReadOnlyDictionary<string, string> values)
    {
        if (Validate() is string problem)
            throw new FormatException(problem);
        var parameters = Parameters;
        if (parameters.Any(key => !values.ContainsKey(key)) || values.Keys.Any(key => !parameters.Contains(key)))
            throw new FormatException("参数需要与片段中的 {{变量}} 一一对应。");
        if (values.Values.Any(value => value.Length > 4096 || value.IndexOf('\0') >= 0))
            throw new FormatException("每个参数最多 4096 个字符。");
        string result = Placeholder.Replace(Script, match => values[match.Groups[1].Value]);
        return result.Length <= 64000 ? result : throw new FormatException("预览超过 64000 个字符。");
    }
}

internal sealed class CommandLibrary
{
    private readonly string path;
    private readonly WorkspaceStorage workspaceStorage;
    private readonly DataContractJsonSerializer format = new(typeof(List<CommandEntry>));
    internal bool ReadFailed { get; private set; }

    internal CommandLibrary(string? directory = null)
    {
        workspaceStorage = new WorkspaceStorage(directory);
        path = Path.Combine(workspaceStorage.DirectoryPath, "commands.v1");
    }

    internal List<CommandEntry> Load()
    {
        try
        {
            if (workspaceStorage.Load() is WorkspaceData combined)
                return combined.Commands;
            if (!File.Exists(path))
                return [];
            var entries = MacroLibrary.Read<List<CommandEntry>>(path, format);
            return Valid(entries) ? entries : throw new SerializationException();
        }
        catch (Exception error) when (MacroLibrary.IsStorageError(error))
        {
            ReadFailed = true;
            return [];
        }
    }

    internal bool Save(List<CommandEntry> entries) => !ReadFailed && Valid(entries) &&
        (workspaceStorage.Update(data => data.Commands = entries) ?? MacroLibrary.Write(path, format, entries));

    internal static bool Valid(List<CommandEntry> entries) => entries.Count <= 2000 &&
        entries.All(entry => entry is not null && entry.Validate() is null) &&
        entries.Select(entry => entry.Id).Distinct().Count() == entries.Count;
}
