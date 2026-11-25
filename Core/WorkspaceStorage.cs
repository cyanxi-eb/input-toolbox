using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace KeyboardTyper;

[DataContract]
internal sealed class WorkspaceData
{
    [DataMember(IsRequired = true)] internal MacroWorkspace Macros { get; set; } = null!;
    [DataMember(IsRequired = true)] internal List<CommandEntry> Commands { get; set; } = [];
    [DataMember(IsRequired = true)] internal List<ServerProfile> Servers { get; set; } = [];

    internal bool IsValid() => Macros is not null && Macros.IsValid() &&
        Commands is not null && CommandLibrary.Valid(Commands) &&
        Servers is not null && ServerLibrary.Valid(Servers);
}

// A successful import activates a single encrypted file so all three libraries commit together.
internal sealed class WorkspaceStorage
{
    private readonly string path;
    private readonly DataContractJsonSerializer format = new(typeof(WorkspaceData));
    internal string DirectoryPath { get; }

    internal WorkspaceStorage(string? directory = null)
    {
        DirectoryPath = directory ?? Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "KeyboardTyper");
        path = Path.Combine(DirectoryPath, "workspace.v1");
    }

    internal WorkspaceData? Load()
    {
        try
        {
            var data = MacroLibrary.Read<WorkspaceData>(path, format);
            return data.IsValid() ? data : throw new SerializationException();
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    internal bool Save(WorkspaceData data) => data.IsValid() && MacroLibrary.Write(path, format, data);

    internal bool? Update(Action<WorkspaceData> update)
    {
        try
        {
            if (Load() is not WorkspaceData data)
                return null;
            update(data);
            return Save(data);
        }
        catch (Exception error) when (MacroLibrary.IsStorageError(error))
        {
            return false;
        }
    }
}
