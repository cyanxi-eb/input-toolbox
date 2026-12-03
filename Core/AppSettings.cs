using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace KeyboardTyper;

[DataContract]
internal sealed class AppSettings
{
    private static readonly object Gate = new();
    private static readonly DataContractJsonSerializer Format = new(typeof(AppSettings));
    private static AppSettings? current;
    private static string PathFor(string? directory = null) =>
        Path.Combine(directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KeyboardTyper"), "settings.json");

    [DataMember] internal int StallSeconds { get; set; } = 60;
    [DataMember] internal bool PreventSleep { get; set; }
    [DataMember] internal bool KeepScreenOn { get; set; }
    [DataMember] internal int DriftCheckSeconds { get; set; } = 30;
    [DataMember] internal int MaxConcurrentRuns { get; set; } = 8;
    [DataMember] internal string EmergencyKey { get; set; } = "Ctrl+Alt+Q";
    [DataMember] internal int HistoryLimit { get; set; } = 200;
    [DataMember] internal bool AutoArmTriggers { get; set; } = true;
    [DataMember] internal bool ActionLog { get; set; } = true;

    internal static AppSettings Current
    {
        get
        {
            lock (Gate)
                return current ??= Load();
        }
    }

    internal static string SettingsPath => PathFor();

    internal static AppSettings Load(string? directory = null)
    {
        string path = PathFor(directory);
        try
        {
            if (!File.Exists(path))
                return new AppSettings();
            using var stream = File.OpenRead(path);
            var value = (AppSettings?)Format.ReadObject(stream) ?? new();
            value.Clamp();
            return value;
        }
        catch (Exception error) when (MacroLibrary.IsStorageError(error) || error is InvalidDataException)
        {
            return new AppSettings();
        }
    }

    internal void Clamp()
    {
        StallSeconds = Math.Max(10, Math.Min(600, StallSeconds));
        DriftCheckSeconds = Math.Max(5, Math.Min(300, DriftCheckSeconds));
        MaxConcurrentRuns = Math.Max(1, Math.Min(16, MaxConcurrentRuns));
        HistoryLimit = Math.Max(20, Math.Min(1000, HistoryLimit));
        EmergencyKey = string.IsNullOrWhiteSpace(EmergencyKey) ? "Ctrl+Alt+Q" : EmergencyKey.Trim();
    }

    internal bool Save(string? directory = null)
    {
        Clamp();
        try
        {
            string path = PathFor(directory);
            MacroLibrary.WriteAtomically(path, destination =>
            {
                using var writer = JsonReaderWriterFactory.CreateJsonWriter(destination, new UTF8Encoding(false), false, true, "  ");
                Format.WriteObject(writer, this);
            });
            return true;
        }
        catch (Exception error) when (MacroLibrary.IsStorageError(error))
        {
            return false;
        }
    }

    internal static void ReplaceCurrent(AppSettings value)
    {
        value.Clamp();
        lock (Gate)
        {
            current = value;
            current.Save();
        }
    }
}
