using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace KeyboardTyper;

internal static class WorkspaceArchive
{
    private const int Version = 1;
    private const string FormatName = "input-toolbox-data";

    internal static void Export(string path, WorkspaceData data)
    {
        if (!data.IsValid())
            throw new FormatException("当前数据无效，无法导出。");

        var document = new Document
        {
            Format = FormatName, Version = Version, Macros = data.Macros, Commands = data.Commands,
            Servers = data.Servers.Select(PortableServer.From).ToList(),
        };
        MacroLibrary.WriteAtomically(path, stream =>
        {
            using var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, new UTF8Encoding(false), false, true, "  ");
            new DataContractJsonSerializer(typeof(Document)).WriteObject(writer, document);
        });
    }

    internal static WorkspaceData Import(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var serializer = new DataContractJsonSerializer(typeof(Document));
            if (serializer.ReadObject(stream) is not Document
                { Format: FormatName, Version: Version, Macros: not null, Commands: not null, Servers: not null } document)
                throw new FormatException("请选择受支持的输入工具箱数据文件。");
            var result = new WorkspaceData
            {
                Macros = document.Macros,
                Commands = document.Commands,
                Servers = document.Servers.Select(server => server?.Build() ??
                    throw new FormatException("数据文件中的服务器方案无效。")).ToList(),
            };
            if (!result.IsValid())
                throw new FormatException("数据文件含无效条目或超出工作台容量。");

            foreach (var recipe in result.Macros.Schemes.SelectMany(scheme => scheme.Macros))
                recipe.AllowProgram = false;
            foreach (var command in result.Commands)
                command.AllowProgram = false;
            return result;
        }
        catch (MacroFormatException error)
        {
            throw new FormatException(error.Message, error);
        }
        catch (Exception error) when (error is SerializationException or XmlException or ArgumentException)
        {
            throw new FormatException("数据文件的 JSON 格式或字段无效。", error);
        }
    }

    internal static (WorkspaceData Data, int Schemes, int Macros, int Commands, int Servers) Merge(
        WorkspaceData current, WorkspaceData incoming)
    {
        var schemes = current.Macros.Schemes.ToList();
        var macroIds = new HashSet<Guid>(schemes.SelectMany(scheme => scheme.Macros).Select(macro => macro.Id));
        int newMacros = 0;
        foreach (var scheme in incoming.Macros.Schemes)
        {
            int index = schemes.FindIndex(existing => existing.Id == scheme.Id);
            var existing = index < 0 ? null : schemes[index];
            var additions = scheme.Macros.Where(macro => macroIds.Add(macro.Id)).ToList();
            newMacros += additions.Count;
            if (existing is null)
                schemes.Add(new MacroScheme { Id = scheme.Id, Name = scheme.Name, Macros = additions });
            else if (additions.Count != 0)
                schemes[index] = new MacroScheme
                {
                    Id = existing.Id, Name = existing.Name, Macros = [.. existing.Macros, .. additions],
                };
        }

        var commandIds = new HashSet<Guid>(current.Commands.Select(command => command.Id));
        var newCommands = incoming.Commands.Where(command => !commandIds.Contains(command.Id)).ToList();
        var localServers = current.Servers.ToDictionary(server => server.Id);
        var importedServers = incoming.Servers.ToDictionary(server => server.Id);
        foreach (var command in newCommands)
        {
            if (localServers.TryGetValue(command.ServerId, out var local) &&
                (!importedServers.TryGetValue(command.ServerId, out var imported) ||
                    !string.Equals(local.Host, imported.Host, StringComparison.OrdinalIgnoreCase) ||
                    local.Port != imported.Port || local.User != imported.User))
                throw new FormatException("导入的命令绑定了与本机同一 ID、连接信息不同的服务器方案。");
        }
        var newServers = incoming.Servers.Where(server => !localServers.ContainsKey(server.Id)).ToList();
        var merged = new WorkspaceData
        {
            Macros = new MacroWorkspace { ActiveScheme = current.Macros.ActiveScheme, Schemes = schemes },
            Commands = [.. current.Commands, .. newCommands],
            Servers = [.. current.Servers, .. newServers],
        };
        if (!merged.IsValid())
            throw new FormatException("合并后的数据超出工作台容量。");
        return (merged, schemes.Count - current.Macros.Schemes.Count, newMacros, newCommands.Count, newServers.Count);
    }

    [DataContract]
    private sealed class Document
    {
        [DataMember(Name = "format", IsRequired = true, Order = 0)] internal string? Format { get; set; }
        [DataMember(Name = "version", IsRequired = true, Order = 1)] internal int Version { get; set; }
        [DataMember(Name = "macros", IsRequired = true, Order = 2)] internal MacroWorkspace? Macros { get; set; }
        [DataMember(Name = "commands", IsRequired = true, Order = 3)] internal List<CommandEntry>? Commands { get; set; }
        [DataMember(Name = "servers", IsRequired = true, Order = 4)] internal List<PortableServer>? Servers { get; set; }
    }

    [DataContract]
    private sealed class PortableServer
    {
        [DataMember(IsRequired = true)] internal Guid Id { get; set; }
        [DataMember(IsRequired = true)] internal string Name { get; set; } = "";
        [DataMember(IsRequired = true)] internal string Host { get; set; } = "";
        [DataMember(IsRequired = true)] internal int Port { get; set; }
        [DataMember(IsRequired = true)] internal string User { get; set; } = "";
        [DataMember] internal string? Note { get; set; }

        internal static PortableServer From(ServerProfile server) => new()
        {
            Id = server.Id, Name = server.Name, Host = server.Host, Port = server.Port, User = server.User,
            Note = server.Note,
        };

        internal ServerProfile Build() => new()
        {
            Id = Id, Name = Name, Host = Host, Port = Port, User = User, Note = Note ?? "",
        };
    }
}
