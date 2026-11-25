using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;

namespace KeyboardTyper;

[DataContract]
internal sealed class ServerProfile
{
    private static readonly Regex HostPattern = new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,253}\z", RegexOptions.CultureInvariant);

    [DataMember] internal Guid Id { get; set; } = Guid.NewGuid();
    [DataMember] internal string Name { get; set; } = "";
    [DataMember] internal string Host { get; set; } = "";
    [DataMember] internal int Port { get; set; } = 22;
    [DataMember] internal string User { get; set; } = "";
    [DataMember] internal string Password { get; set; } = "";
    [DataMember] internal string Note { get; set; } = "";

    public override string ToString() => $"{Name} · {User}@{Host}" + (Port == 22 ? "" : $":{Port}");

    internal string? Validate()
    {
        if (Id == Guid.Empty || string.IsNullOrWhiteSpace(Name) || Name.Length > 60 || Name.Any(char.IsControl))
            return "服务器名称需要 1–60 个字符。";
        if (string.IsNullOrWhiteSpace(Host) || !HostPattern.IsMatch(Host))
            return "服务器地址只能包含字母、数字、点、短横线和下划线。";
        if (Port is < 1 or > 65535)
            return "端口需要在 1–65535 之间。";
        if (string.IsNullOrWhiteSpace(User) || User.Length > 64 || User.Any(char.IsControl))
            return "登录用户名需要 1–64 个字符。";
        if (Password is null || Password.Length > 200 || Password.IndexOf('\0') >= 0)
            return "密码最多 200 个字符。";
        if (Note is null || Note.Length > 300 || Note.Any(char.IsControl))
            return "备注最多 300 个字符。";
        return null;
    }
}

internal sealed class ServerLibrary
{
    private readonly string path;
    private readonly WorkspaceStorage workspaceStorage;
    private readonly DataContractJsonSerializer format = new(typeof(List<ServerProfile>));
    internal bool ReadFailed { get; private set; }

    internal ServerLibrary(string? directory = null)
    {
        workspaceStorage = new WorkspaceStorage(directory);
        path = Path.Combine(workspaceStorage.DirectoryPath, "servers.v1");
    }

    internal List<ServerProfile> Load()
    {
        try
        {
            if (workspaceStorage.Load() is WorkspaceData combined)
                return combined.Servers;
            if (!File.Exists(path))
                return [];
            var servers = MacroLibrary.Read<List<ServerProfile>>(path, format);
            return Valid(servers) ? servers : throw new SerializationException();
        }
        catch (Exception error) when (MacroLibrary.IsStorageError(error))
        {
            ReadFailed = true;
            return [];
        }
    }

    internal bool Save(List<ServerProfile> servers) => !ReadFailed && Valid(servers) &&
        (workspaceStorage.Update(data => data.Servers = servers) ?? MacroLibrary.Write(path, format, servers));

    internal static bool Valid(List<ServerProfile> servers) => servers.Count <= 100 &&
        servers.All(server => server is not null && server.Validate() is null) &&
        servers.Select(server => server.Id).Distinct().Count() == servers.Count;
}
