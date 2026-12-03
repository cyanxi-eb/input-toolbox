using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace KeyboardTyper;

[DataContract]
internal sealed class RunHistoryEntry
{
    [DataMember] internal DateTime StartedLocal { get; set; }
    [DataMember] internal string Report { get; set; } = "";
}

internal sealed class RunHistoryStore
{
    private readonly string path;
    private readonly DataContractJsonSerializer format = new(typeof(List<RunHistoryEntry>));

    internal RunHistoryStore(string directory) => path = Path.Combine(directory, "run-history.v1");

    internal List<RunHistoryEntry> Load()
    {
        try
        {
            if (!File.Exists(path))
                return [];
            var entries = MacroLibrary.Read<List<RunHistoryEntry>>(path, format);
            return entries.Count <= AppSettings.Current.HistoryLimit && entries.TrueForAll(entry =>
                entry is not null && entry.Report.Length <= 2000) ? entries : [];
        }
        catch (Exception error) when (MacroLibrary.IsStorageError(error))
        {
            return [];
        }
    }

    internal bool Save(IEnumerable<RunHistoryEntry> source)
    {
        var entries = new List<RunHistoryEntry>(source);
        return entries.Count <= AppSettings.Current.HistoryLimit && entries.TrueForAll(entry =>
            entry is not null && entry.Report.Length <= 2000) &&
            MacroLibrary.Write(path, format, entries);
    }
}
