using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Collections.Generic;

namespace KeyboardTyper;

[DataContract]
internal sealed class AppSettings
{
    private static readonly object Gate = new();
    private static readonly DataContractJsonSerializer Format = new(typeof(AppSettings));
    private static AppSettings? current;
    private static string? checksDirectory;
    internal static string DataDirectory => checksDirectory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeyboardTyper");
    private static string PathFor(string? directory = null) =>
        Path.Combine(directory ?? DataDirectory, "settings.json");

    [DataMember] internal int StallSeconds { get; set; } = 60;
    [DataMember] internal bool PreventSleep { get; set; }
    [DataMember] internal bool KeepScreenOn { get; set; }
    [DataMember] internal int MaxConcurrentRuns { get; set; } = 8;
    [DataMember] internal int HistoryLimit { get; set; } = 200;
    [DataMember] internal bool AutoArmTriggers { get; set; } = true;
    [DataMember] internal bool ActionLog { get; set; } = true;
    [DataMember] internal ThemeMode Appearance { get; set; } = ThemeMode.Dark;

    internal AppSettings Clone() => (AppSettings)MemberwiseClone();

    internal static AppSettings Current
    {
        get
        {
            lock (Gate)
            {
                if (current is not null)
                    return current;
                var corrected = new List<string>();
                current = Load(null, corrected);
                foreach (string correction in corrected)
                    RunLog.Write("SettingsChanged", correction);
                return current;
            }
        }
    }

    internal static string SettingsPath => PathFor();

    internal static AppSettings Load(string? directory = null, List<string>? corrected = null)
    {
        string path = PathFor(directory);
        try
        {
            if (!File.Exists(path))
                return new AppSettings();
            using var stream = File.OpenRead(path);
            var value = (AppSettings?)Format.ReadObject(stream) ?? new();
            var original = (AppSettings)value.MemberwiseClone();
            value.Clamp();
            corrected?.AddRange(value.ChangesFrom(original));
            return value;
        }
        catch (Exception error) when (MacroLibrary.IsStorageError(error) || error is InvalidDataException)
        {
            corrected?.Add("设置文件无法读取，已载入默认值。");
            return new AppSettings();
        }
    }

    internal void Clamp()
    {
        StallSeconds = Math.Max(10, Math.Min(600, StallSeconds));
        MaxConcurrentRuns = Math.Max(1, Math.Min(16, MaxConcurrentRuns));
        HistoryLimit = Math.Max(20, Math.Min(1000, HistoryLimit));
        KeepScreenOn &= PreventSleep;
        if (!Enum.IsDefined(typeof(ThemeMode), Appearance))
            Appearance = ThemeMode.Dark;
    }

    [OnDeserializing]
    private void SetDefaults(StreamingContext context)
    {
        StallSeconds = 60;
        MaxConcurrentRuns = 8;
        HistoryLimit = 200;
        AutoArmTriggers = ActionLog = true;
        Appearance = ThemeMode.Dark;
    }

    private IEnumerable<string> ChangesFrom(AppSettings before)
    {
        if (StallSeconds != before.StallSeconds) yield return $"输入引擎无响应判定 · {before.StallSeconds} → {StallSeconds}";
        if (MaxConcurrentRuns != before.MaxConcurrentRuns) yield return $"同时运行上限 · {before.MaxConcurrentRuns} → {MaxConcurrentRuns}";
        if (HistoryLimit != before.HistoryLimit) yield return $"历史上限 · {before.HistoryLimit} → {HistoryLimit}";
        if (PreventSleep != before.PreventSleep) yield return $"防止系统休眠 · {before.PreventSleep} → {PreventSleep}";
        if (KeepScreenOn != before.KeepScreenOn) yield return $"保持屏幕常亮 · {before.KeepScreenOn} → {KeepScreenOn}";
        if (AutoArmTriggers != before.AutoArmTriggers) yield return $"启动时自动启用触发器 · {before.AutoArmTriggers} → {AutoArmTriggers}";
        if (ActionLog != before.ActionLog) yield return $"动作日志 · {before.ActionLog} → {ActionLog}";
        if (Appearance != before.Appearance) yield return $"外观 · {Theme.ModeName(before.Appearance)} → {Theme.ModeName(Appearance)}";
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

    internal static bool TryApply(AppSettings value)
    {
        AppSettings before = Current;
        if (!value.Save())
            return false;
        lock (Gate)
            current = value;
        foreach (string change in value.ChangesFrom(before))
            RunLog.Write("SettingsChanged", change);
        return true;
    }

    internal static void UseChecksDirectory(string directory)
    {
        lock (Gate)
        {
            if (current is not null)
                throw new InvalidOperationException("检查目录须在加载设置前指定。");
            checksDirectory = directory;
        }
    }
}
