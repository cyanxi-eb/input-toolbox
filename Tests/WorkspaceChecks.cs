using System;
using System.IO;
using System.Linq;

namespace KeyboardTyper.Checks;

internal static class WorkspaceChecks
{
    internal static void Run()
    {
        string directory = Path.Combine(Path.GetTempPath(), "InputToolbox.Transfer." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            RoundTrip(directory);
        }
        finally
        {
            foreach (string file in Directory.GetFiles(directory))
                File.Delete(file);
            string workspacePath = Path.Combine(directory, "workspace.v1");
            if (Directory.Exists(workspacePath))
                Directory.Delete(workspacePath);
            Directory.Delete(directory);
        }
    }

    private static void RoundTrip(string directory)
    {
        string exportPath = Path.Combine(directory, "transfer.inputtoolbox.json");
        const string fakePassword = "test-only-passphrase";
        var source = new WorkspaceData { Macros = MacroWorkspace.Create() };
        var scheme = source.Macros.Schemes.Single();
        scheme.Name = "示例方案";
        scheme.Macros.Add(new MacroRecipe
        {
            Name = "等待", Steps = [new MacroStep { Kind = ActionKind.Wait, Units = 20 }],
            Trigger = new MacroTrigger { Kind = TriggerKind.Interval, TargetExe = "notepad.exe", Seconds = 90 },
            AllowProgram = true,
        });
        var server = new ServerProfile
        {
            Name = "示例服务器", Host = "192.0.2.10", User = "example-user", Password = fakePassword,
        };
        source.Servers.Add(server);
        source.Commands.Add(new CommandEntry
        {
            Name = "示例命令", Driver = CommandDriver.Ssh, ServerId = server.Id, Script = "echo sample",
            AllowProgram = true,
        });

        WorkspaceArchive.Export(exportPath, source);
        string json = File.ReadAllText(exportPath);
        Require(!json.Contains(fakePassword) && !json.Contains("\"Password\"") &&
            server.Password == fakePassword, "Export leaked or changed the source password.");
        var imported = WorkspaceArchive.Import(exportPath);
        var importedMacro = imported.Macros.Schemes.Single().Macros.Single();
        Require(importedMacro.Trigger?.Seconds == 90 && !importedMacro.AllowProgram &&
            importedMacro.Steps.Single().Duration == 20, "Macro content or import permissions changed.");
        Require(imported.Commands.Single().ServerId == server.Id && !imported.Commands.Single().AllowProgram &&
            imported.Servers.Single().Password == "", "Command binding or credentials did not round-trip safely.");

        var macros = new MacroLibrary(directory);
        var commands = new CommandLibrary(directory);
        var servers = new ServerLibrary(directory);
        var storage = new WorkspaceStorage(directory);
        var local = new WorkspaceData { Macros = MacroWorkspace.Create(), Servers = [server] };
        var localScheme = local.Macros.Schemes.Single();
        localScheme.Macros.Add(new MacroRecipe
        {
            Name = "本机宏", Steps = [new MacroStep { Kind = ActionKind.Wait, Units = 10 }], AllowProgram = true,
        });
        Require(macros.TrySave(local.Macros) && servers.Save(local.Servers) && storage.Load() is null,
            "Could not create the pre-import libraries.");
        var merge = WorkspaceArchive.Merge(local, imported);
        Require(merge.Schemes == 1 && merge.Macros == 1 && merge.Commands == 1 && merge.Servers == 0 &&
            merge.Data.Macros.ActiveScheme == localScheme.Id, "Merge did not preserve the active local scheme.");

        string workspacePath = Path.Combine(directory, "workspace.v1");
        Directory.CreateDirectory(workspacePath);
        Require(!storage.Save(merge.Data), "Import unexpectedly saved to a blocked path.");
        Directory.Delete(workspacePath);
        Require(macros.Load().Schemes.Count == 1 && commands.Load().Count == 0 && servers.Load().Count == 1,
            "A failed import modified the original data.");
        Require(storage.Save(merge.Data), "Could not commit the merged data.");

        var reloaded = new WorkspaceData { Macros = macros.Load(), Commands = commands.Load(), Servers = servers.Load() };
        Require(reloaded.Macros.Schemes.Count == 2 && reloaded.Commands.Single().ServerId == server.Id &&
            reloaded.Servers.Single().Password == fakePassword &&
            reloaded.Macros.Schemes.First().Macros.Single().AllowProgram, "Reload changed imported or local data.");
        Require(File.Exists(Path.Combine(directory, "macros.v2")) && File.Exists(Path.Combine(directory, "servers.v1")),
            "Import removed a legacy library.");
        var replay = WorkspaceArchive.Merge(reloaded, imported);
        Require(replay.Schemes + replay.Macros + replay.Commands + replay.Servers == 0, "Reimport duplicated data.");

        reloaded.Commands.Single().Name = "导入后编辑";
        Require(commands.Save(reloaded.Commands) && commands.Load().Single().Name == "导入后编辑" &&
            macros.Load().Schemes.Count == 2 && servers.Load().Single().Password == fakePassword,
            "A post-import save changed another library.");

        imported.Commands.Single().Id = Guid.NewGuid();
        imported.Servers.Single().Host = "198.51.100.20";
        Reject(() => WorkspaceArchive.Merge(reloaded, imported), "Import silently rebound a command to a different host.");
        File.WriteAllText(exportPath, json.Replace("\"version\": 1", "\"version\": 2"));
        Reject(() => WorkspaceArchive.Import(exportPath), "Import accepted an unsupported format version.");
        File.WriteAllText(exportPath, "{");
        Reject(() => WorkspaceArchive.Import(exportPath), "Import accepted truncated JSON.");
    }

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (FormatException) { return; }
        throw new InvalidOperationException(message);
    }

    private static void Require(bool result, string message)
    {
        if (!result)
            throw new InvalidOperationException(message);
    }
}
