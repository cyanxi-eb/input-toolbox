using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KeyboardTyper.Checks;

internal static class CommandChecks
{
    internal static async Task CheckRunner()
    {
        var template = new CommandEntry { Name = "template", Script = "select {{number}}", AllowProgram = true };
        Require(template.Render(new Dictionary<string, string> { ["number"] = "42" }) == "select 42", "Template rendering failed.");
        Require(template.ValidateExecution() is not null, "A fill-only template may not execute.");
        template.Driver = CommandDriver.Cmd;
        Require(template.ValidateExecution() is not null, "Unbound template ran through CMD.");

        var native = await CommandRunner.Execute(new CommandEntry
        {
            Name = "cmd fixture", Driver = CommandDriver.Cmd, Script = "echo 测试\r\n>&2 echo expected-error\r\nexit /b 7",
        }, CancellationToken.None);
        Require(native.State == "failed" && native.ExitCode == 7 && native.Stdout.Contains("测试") &&
            native.Stderr.Contains("expected-error"), $"CMD result was wrong: {native.State} / {native.ExitCode} / {native.Error} / {native.Stdout} / {native.Stderr}");

        if (OnPath("pwsh.exe"))
        {
            var pwsh = await CommandRunner.Execute(new CommandEntry
            {
                Name = "powershell fixture", Driver = CommandDriver.PowerShell7,
                Script = "[Console]::WriteLine('Unicode-测试'); [Console]::Error.WriteLine('stderr-fixture'); exit 5",
            }, CancellationToken.None);
            Require(pwsh.ExitCode == 5 && pwsh.Stdout.Contains("Unicode-测试") && pwsh.Stderr.Contains("stderr-fixture"),
                $"PowerShell output or exit code was wrong: {pwsh.ExitCode} / {pwsh.Error} / {pwsh.Stdout} / {pwsh.Stderr}");
            var streamed = new List<(DateTime At, string Text)>();
            var live = await CommandRunner.Execute(new CommandEntry
            {
                Name = "stream fixture", Driver = CommandDriver.PowerShell7,
                Script = "[Console]::Out.Write('live-1' + [Environment]::NewLine); Start-Sleep -Milliseconds 900; [Console]::Out.Write('live-2')",
            }, CancellationToken.None, null, text => { lock (streamed) streamed.Add((DateTime.UtcNow, text)); });
            Require(live.State == "succeeded" && string.Concat(streamed.Select(item => item.Text)).Contains("live-1"),
                "Streamed output did not reach the callback.");
            Require(streamed.Count > 0 && (DateTime.UtcNow - streamed[0].At).TotalMilliseconds > 500,
                "Output was not streamed while the command was still running.");
            var delayed = new CommandEntry
            {
                Name = "timeout fixture", Driver = CommandDriver.PowerShell7,
                Script = "Start-Sleep -Seconds 30", TimeoutSeconds = 1,
            };
            Require((await CommandRunner.Execute(delayed, CancellationToken.None)).State == "timed_out", "Timeout did not stop the process.");
            delayed.TimeoutSeconds = 20;
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
            Require((await CommandRunner.Execute(delayed, cancellation.Token)).State == "cancelled", "Cancellation did not stop the process.");
        }
        if (OnPath("sqlite3.exe"))
        {
            string path = Path.Combine(Path.GetTempPath(), $"InputToolbox-query-{Guid.NewGuid():N}.db");
            File.WriteAllBytes(path, []);
            try
            {
                var result = await CommandRunner.Execute(new CommandEntry
                {
                    Name = "SQLite fixture", Driver = CommandDriver.SQLite, Destination = path, Script = "select 6 * 7;",
                }, CancellationToken.None);
                Require(result.State == "succeeded" && result.Stdout.Trim() == "42", "SQLite did not return the test query result.");
            }
            finally
            {
                File.Delete(path);
            }
        }
    }

    internal static void CheckLiveView()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"InputToolbox-live-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            using var host = new Form
            {
                ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000),
                Size = new Size(980, 640),
            };
            using var page = new CommandPage(new CommandLibrary(folder), new ServerLibrary(folder));
            host.Controls.Add(page);
            host.Show();
            Application.DoEvents();

            var run = new WorkbenchRun("实时输出夹具", "command", true);
            page.DisplayRun(run);
            var output = (TextBox)typeof(CommandPage)
                .GetField("output", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            var deadline = DateTime.UtcNow.AddMilliseconds(1400);
            int line = 0;
            while (DateTime.UtcNow < deadline)
            {
                run.Append($"line-{++line}\r\n");
                Application.DoEvents();
                Thread.Sleep(120);
            }
            Require(run.Active && output.Text.Contains("line-3"),
                $"Live output did not appear while the run was still active: {output.Text}");

            bool asked = false;
            run.Cancel = () => asked = true;
            var cancelButton = Descendants(page).OfType<Button>().Single(item => item.Text == "取消执行");
            cancelButton.PerformClick();
            Require(asked && run.State == "cancelling",
                $"The cancel button did not ask the run to stop: state={run.State} asked={asked}");
            Application.DoEvents();
            Require(CommandPage.StateLabel(run.State) == "取消中", "A cancelling run was not labelled 取消中.");

            run.Complete("cancelled", null, new CommandResult { State = "cancelled", Stdout = "partial-output" });
            page.DisplayRun(run);
            Require(!run.Active && output.Text.Contains("partial-output") && !output.Text.Contains("line-"),
                $"The cancelled run did not show its partial output: {output.Text}");

            run.Complete("succeeded", null, new CommandResult { State = "succeeded", ExitCode = 0, Stdout = "final-output" });
            page.DisplayRun(run);
            Require(output.Text.Contains("final-output") && !output.Text.Contains("line-"),
                $"The finished run did not replace the live buffer: {output.Text}");
            host.Close();
        }
        finally
        {
            foreach (string file in new[] { "commands.v1", "servers.v1" })
                File.Delete(Path.Combine(folder, file));
            Directory.Delete(folder);
        }
    }

internal static void CheckPrettyOutput()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"InputToolbox-pretty-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            using var host = new Form
            {
                ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000),
                Size = new Size(980, 640),
            };
            using var page = new CommandPage(new CommandLibrary(folder), new ServerLibrary(folder));
            host.Controls.Add(page);
            host.Show();
            Application.DoEvents();
            var output = (TextBox)typeof(CommandPage)
                .GetField("output", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;

            var run = new WorkbenchRun("JSON 夹具", "command", true);
            page.DisplayRun(run);
            run.Complete("succeeded", null, new CommandResult
            {
                State = "succeeded", ExitCode = 0,
                Stdout = "[{\"version\":\"v1\",\"files\":391,\"active\":true}]",
            });
            page.DisplayRun(run);
            Require(output.Text.Split('\n').Length >= 5 && output.Text.Contains("\"version\": \"v1\""),
                $"Compact JSON was not indented: {output.Text}");

            run.Complete("succeeded", null, new CommandResult { State = "succeeded", ExitCode = 0, Stdout = "plain text" });
            page.DisplayRun(run);
            Require(output.Text.Contains("plain text"), $"Plain output was changed: {output.Text}");

            run.Complete("succeeded", null, new CommandResult { State = "succeeded", ExitCode = 0, Stdout = "one\ntwo\r\nthree" });
            page.DisplayRun(run);
            Require(output.Text == "one" + Environment.NewLine + "two" + Environment.NewLine + "three",
                $"LF-only output was not turned into visible lines: {output.Text.Replace("\r", "<CR>").Replace("\n", "<LF>")}");
            host.Close();
        }
        finally
        {
            foreach (string file in new[] { "commands.v1", "servers.v1" })
                File.Delete(Path.Combine(folder, file));
            Directory.Delete(folder);
        }
    }

    internal static ServerProfile CheckServers()
    {
        var local = new ServerProfile
        {
            Name = "示例主机", Host = "192.0.2.10", User = "example-user", Password = "example-pass", Note = "示例备注",
        };
        Require(local.Validate() is null, "A valid server was rejected.");
        Require(new ServerProfile { Name = "坏地址", Host = "192.0.2.10 -oProxyCommand=x", User = "root" }.Validate() is not null,
            "A host containing shell syntax was accepted.");
        Require(new ServerProfile { Name = "", Host = "192.0.2.10", User = "root" }.Validate() is not null,
            "A nameless server was accepted.");

        var folder = Path.Combine(Path.GetTempPath(), $"InputToolbox-servers-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var jump = new ServerProfile { Name = "第二台主机", Host = "198.51.100.20", Port = 2222, User = "example-user", Password = "example-pass" };
            Require(new ServerLibrary(folder).Save([local, jump]), "Could not store servers.");
            var loaded = new ServerLibrary(folder).Load();
            Require(loaded.Count == 2 && loaded[1].Port == 2222 && loaded[1].Password == "example-pass" && loaded[0].Note == "示例备注",
                "Stored servers did not round-trip.");

            var entry = new CommandEntry { Name = "ssh", Driver = CommandDriver.Cmd, Script = "hostname", ServerId = local.Id };
            Require(entry.ValidateExecution() is not null, "A server-bound command ran through a local driver.");
            entry.Driver = CommandDriver.Ssh;
            Require(entry.ValidateExecution() is null, $"A server-bound SSH command was rejected: {entry.ValidateExecution()}");
            var commands = new CommandLibrary(folder);
            Require(commands.Save([entry]) && new CommandLibrary(folder).Load().Single().ServerId == local.Id,
                "The command lost its server binding.");
        }
        finally
        {
            foreach (string file in new[] { "servers.v1", "commands.v1" })
                File.Delete(Path.Combine(folder, file));
            Directory.Delete(folder);
        }
        return local;
    }

    internal static void CheckHost(string toolPath, string? screenshot)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"InputToolbox-control-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var commands = new CommandLibrary(folder);
            var macros = new MacroLibrary(folder);
            var allowed = new CommandEntry
            {
                Name = "测试命令", Driver = CommandDriver.Cmd, Script = "echo input-toolbox-42", AllowProgram = true,
            };
            var denied = new CommandEntry { Name = "未开放的命令", Driver = CommandDriver.Cmd, Script = "echo hidden-source-string" };
            var template = new CommandEntry { Name = "SQL 模板", Script = "SELECT {{number}};", AllowProgram = true };
            var macro = new MacroRecipe
            {
                Name = "接口宏", Steps = [new MacroStep { Kind = ActionKind.Wait, Units = 12000 }], AllowProgram = true,
            };
            var secondMacro = new MacroRecipe
            {
                Name = "第二个接口宏", Steps = [new MacroStep { Kind = ActionKind.Wait, Units = 12000 }], AllowProgram = true,
            };
            var servers = new ServerLibrary(folder);
            Require(commands.Save([allowed, denied, template]) && macros.TrySave(MacroWorkspace.Create([macro, secondMacro])) &&
                servers.Save([CheckServers()]), "Could not seed control test.");
            string jsonFile = Path.Combine(folder, "macro.json");
            File.WriteAllText(jsonFile, MacroCode.Write(macro));

            Application.EnableVisualStyles();
            const BindingFlags privateInstance = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            using var window = new MainForm(watchDesktop: false, library: macros, commandLibrary: commands,
                serverLibrary: servers)
            {
                ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000),
            };
            Exception? failure = null;
            bool complete = false;
            using var watchdog = new System.Windows.Forms.Timer { Interval = 25000 };
            watchdog.Tick += (_, _) => { watchdog.Stop(); window.Close(); };
            window.Shown += async (_, _) =>
            {
                watchdog.Start();
                try
                {
                    var toggle = Descendants(window).OfType<CheckBox>().Single(item => item.Text == "启用本机 CLI / MCP");
                    toggle.Checked = true;
                    await Task.Run(() => CheckClient(toolPath, jsonFile, allowed.Id, denied.Id, template.Id, macro.Id, secondMacro.Id));
                    toggle.Checked = false;
                    var unavailable = await Task.Run(() => Call(toolPath, "list"));
                    Require(LocalWire.GetText(LocalWire.GetObject(unavailable, "error"), "code") == "host_unavailable",
                        "The desktop interface still accepted requests after it was disabled.");
                    toggle.Checked = true;
                    Require((await Task.Run(() => Call(toolPath, "list")))["ok"] is true, "The desktop interface could not restart.");
                    if (screenshot is not null)
                    {
                        var button = Descendants(window).OfType<Button>().Single(item => item.Text == "命令工作台");
                        button.PerformClick();
                        var commandPage = (CommandPage)typeof(MainForm).GetField("commands", privateInstance)!.GetValue(window)!;
                        var run = new WorkbenchRun(allowed.Name, "command", false);
                        run.Complete("succeeded", null, new CommandResult { State = "succeeded", ExitCode = 0, Stdout = "input-toolbox-42" });
                        commandPage.DisplayRun(run);
                        window.PerformLayout();
                        using var image = new Bitmap(window.Width, window.Height);
                        window.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                        image.Save(screenshot, System.Drawing.Imaging.ImageFormat.Png);
                    }
                    complete = true;
                }
                catch (Exception problem)
                {
                    failure = problem;
                }
                finally
                {
                    watchdog.Stop();
                    window.Close();
                }
            };
            Application.Run(window);
            if (failure is not null)
                throw new InvalidOperationException("Actual CLI/MCP check failed.", failure);
            Require(complete, "Timed out checking CLI/MCP against the desktop host.");
        }
        finally
        {
            foreach (string file in new[] { "macros.v2", "commands.v1", "servers.v1", "macro.json", "run-history.v1" })
                File.Delete(Path.Combine(folder, file));
            Directory.Delete(folder);
        }
    }

    private static void CheckClient(string exe, string json, Guid command, Guid denied, Guid template, Guid macro, Guid secondMacro)
    {
        var list = Call(exe, "list");
        Require(list["ok"] is true && !LocalWire.Encode(list).Contains("hidden-source-string"), "Catalog leaked command source or is unavailable.");
        Require(Call(exe, "validate", "macro", json)["ok"] is true, "CLI could not validate macro code.");
        var preview = Call(exe, "preview", template.ToString(), "number=42");
        Require(LocalWire.GetText(LocalWire.GetObject(preview, "data"), "text") == "SELECT 42;", "CLI preview returned the wrong text.");
        var permission = Call(exe, "run", "command", denied.ToString());
        Require(LocalWire.GetText(LocalWire.GetObject(permission, "error"), "code") == "permission_denied", "Program permission gate failed.");
        var completed = LocalWire.GetObject(Call(exe, "run", "command", command.ToString(), "--wait"), "data");
        Require(LocalWire.GetText(completed, "state") == "succeeded" &&
            LocalWire.GetText(completed, "stdout").Contains("input-toolbox-42"), "CLI execution did not return the command output.");
        string macroRun = LocalWire.GetText(LocalWire.GetObject(Call(exe, "run", "macro", macro.ToString()), "data"), "runId");
        Require(LocalWire.GetText(LocalWire.GetObject(Call(exe, "status", macroRun), "data"), "state") == "running",
            "The program macro was not running.");
        string secondMacroRun = LocalWire.GetText(LocalWire.GetObject(Call(exe, "run", "macro", secondMacro.ToString()), "data"), "runId");
        Require(LocalWire.GetText(LocalWire.GetObject(Call(exe, "cancel", macroRun), "data"), "state") == "cancelled",
            "Could not cancel the desktop macro.");
        Require(LocalWire.GetText(LocalWire.GetObject(Call(exe, "status", secondMacroRun), "data"), "state") == "running",
            "Cancelling one program macro stopped the other.");
        Require(LocalWire.GetText(LocalWire.GetObject(Call(exe, "cancel", secondMacroRun), "data"), "state") == "cancelled",
            "The second run was not tracked independently.");

        using var mcp = Start(exe, "mcp");
        try
        {
            var init = Rpc(mcp, new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { protocolVersion = "2025-11-25" } });
            Require(LocalWire.GetText(LocalWire.GetObject(init, "result"), "protocolVersion") == "2025-11-25", "MCP handshake failed.");
            mcp.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
            var discovery = Rpc(mcp, new { jsonrpc = "2.0", id = 2, method = "tools/list" });
            Require(LocalWire.Encode(discovery).Contains("toolbox_cancel"), "MCP advertised an incomplete tool list.");
            var status = Rpc(mcp, new
            {
                jsonrpc = "2.0", id = 3, method = "tools/call",
                @params = new { name = "toolbox_status", arguments = new { id = macroRun } },
            });
            Require(!((bool)LocalWire.GetObject(status, "result")["isError"]!) && LocalWire.Encode(status).Contains("cancelled"),
                "MCP could not read the actual host run state.");
            var mcpRun = Rpc(mcp, new
            {
                jsonrpc = "2.0", id = 4, method = "tools/call",
                @params = new { name = "toolbox_run", arguments = new { kind = "command", id = command.ToString() } },
            });
            var reply = LocalWire.GetObject(LocalWire.GetObject(mcpRun, "result"), "structuredContent");
            Require(reply["ok"] is true && LocalWire.GetText(LocalWire.GetObject(reply, "data"), "runId").Length > 0,
                "MCP did not start an actual command.");
            mcp.StandardInput.Close();
            Require(mcp.WaitForExit(3000) && mcp.ExitCode == 0, "MCP server did not exit on EOF.");
        }
        finally
        {
            if (!mcp.HasExited)
                mcp.Kill();
        }
    }

    private static Dictionary<string, object?> Rpc(Process mcp, object request)
    {
        mcp.StandardInput.WriteLine(LocalWire.Encode(request));
        Task<string?> line = mcp.StandardOutput.ReadLineAsync();
        Require(line.Wait(4500) && line.Result is not null, "MCP did not respond.");
        return LocalWire.Decode(line.Result!);
    }

    private static Dictionary<string, object?> Call(string exe, params string[] args)
    {
        using var process = Start(exe, args);
        var read = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(6500))
        {
            process.Kill();
            throw new InvalidOperationException("CLI timed out.");
        }
        return LocalWire.Decode(read.GetAwaiter().GetResult());
    }

    private static Process Start(string exe, params string[] args) => Process.Start(new ProcessStartInfo(
        exe, string.Join(" ", args.Select(CommandRunner.QuoteArgument)))
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
        StandardOutputEncoding = LocalWire.Utf8,
    }) ?? throw new Win32Exception();

    private static bool OnPath(string exe) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')
        .Any(directory => directory.Length > 0 && File.Exists(Path.Combine(directory.Trim('"'), exe)));

    private static IEnumerable<Control> Descendants(Control control) =>
        control.Controls.Cast<Control>().SelectMany(child => new[] { child }.Concat(Descendants(child)));

    private static void Require(bool result, string message)
    {
        if (!result)
            throw new InvalidOperationException(message);
    }
}
