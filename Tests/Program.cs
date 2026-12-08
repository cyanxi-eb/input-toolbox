using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Reflection;

namespace KeyboardTyper.Checks;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string? checksDirectory = null;
        try
        {
            if (args.Length == 0 && Environment.GetEnvironmentVariable(DesktopChecks.ReportVariable) is string report)
            {
                DesktopChecks.Receive(report);
                return 0;
            }
            if (args.Length is 2 or 3 && args[0] == "--input-receiver")
            {
                uint mouseMessageTag = 0;
                if (args.Length == 3 && !uint.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out mouseMessageTag))
                {
                    Console.Error.WriteLine("Invalid --input-receiver tag: expected an unsigned 32-bit integer (0–4294967295).");
                    return 2;
                }
                GestureDesktopChecks.Receive(args[1], mouseMessageTag);
                return 0;
            }
            if (args.Length == 1 && args[0] == "--precision-idle")
            {
                PrecisionChecks.CheckIdle();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--g502-read")
            {
                using var device = G502Hid.Open();
                device.Initialize();
                Console.WriteLine($"G502 HERO: HID device handle opened, mode {device.Mode}, {device.Mapping.Length} button slots read.");
                return 0;
            }
            checksDirectory = Path.Combine(Path.GetTempPath(), $"InputToolbox-checks-{Guid.NewGuid():N}");
            AppSettings.UseChecksDirectory(checksDirectory);
            CheckInputReceiverArgument();
            CheckLoops();
            CheckClocks();
            CheckLibraryAndCode();
            WorkspaceChecks.Run();
            CheckMacroSearch();
            CheckCommandSearch();
            CheckMacroPreflight();
            CheckActionCatalogAndHistory();
            CheckAi().GetAwaiter().GetResult();
            CommandChecks.CheckRunner().GetAwaiter().GetResult();
            CommandChecks.CheckLiveView();
            CommandChecks.CheckPrettyOutput();
            CheckEditorExecutionOrder();
            CheckTimelineDrop();
            CheckTimelineLayout();
            CheckTimelineInsertion();
            CheckSequenceEditing();
            CheckParallelEditing();
            CheckScratchText();
            CheckRunningIndicators();
            CheckSchemeManage();
            CheckTriggerOverview();
            CheckListReorder();
            MacroInputChecks.Run();
            SchedulerChecks.Run();
            LaneChecks.Run();
            TriggerChecks.Run();
            PrecisionChecks.Run();
            PrecisionChecks.CheckSleepNotification();
            SettingsChecks.Run();
            DriftChecks.Run();
            LogChecks.Run();
            OmmErgonomicsChecks.Run();
            bool skipped = false;
            if (args.Length == 1 && args[0] == "--desktop")
                skipped = DesktopChecks.Run();
            else if (args.Length == 1 && args[0] is "--desktop-input" or "--desktop-concurrent" or "--desktop-lanes" or
                     "--desktop-triggers" or "--desktop-precision" or "--desktop-endurance" or "--desktop-scenario")
                skipped = GestureDesktopChecks.Run(args[0], concurrent: args[0] == "--desktop-concurrent",
                    lanes: args[0] == "--desktop-lanes", triggers: args[0] == "--desktop-triggers",
                    precision: args[0] == "--desktop-precision", endurance: args[0] == "--desktop-endurance",
                    scenario: args[0] == "--desktop-scenario");
            else if (args.Length == 1)
                RenderForm(args[0]);
            else if (args.Length == 2 && args[0] == "--compact")
                RenderForm(args[1], compact: true);
            else if (args.Length == 2 && args[0] == "--timeline")
                RenderForm(args[1], timeline: true);
            else if (args.Length == 2 && args[0] == "--parallel")
                RenderParallelDialog(args[1]);
            else if (args.Length == 2 && args[0] is "--palette" or "--compact-palette")
                RenderForm(args[1], compact: args[0] == "--compact-palette", openPalette: true);
            else if (args.Length == 2 && args[0] == "--settings")
                RenderForm(args[1], settings: true);
            else if (args.Length == 2 && args[0] is "--slotboard" or "--slotboard-gshift")
                RenderForm(args[1], slotBoard: true, gShiftLayer: args[0] == "--slotboard-gshift");
            else if (args.Length is >= 2 and <= 4 && args[0] == "--control")
            {
                bool desktop = args.Skip(2).Contains("--desktop-precision");
                CommandChecks.CheckHost(Path.GetFullPath(args[1]), args.Skip(2).FirstOrDefault(arg => arg != "--desktop-precision"));
                if (desktop && GestureDesktopChecks.Run("--desktop-precision", precision: true))
                {
                    skipped = true;
                    Console.WriteLine("Control desktop precision: skipped (desktop exit 3).");
                }
            }
            if (skipped)
            {
                Console.WriteLine($"Macro checks passed (desktop checks SKIPPED: {args[0]}).");
                return 3;
            }
            Console.WriteLine("Macro checks passed.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            if (checksDirectory is not null && RunLog.WaitForWrites(2000) && Directory.Exists(checksDirectory))
            {
                try { Directory.Delete(checksDirectory, recursive: true); }
                catch (Exception error) when (MacroLibrary.IsStorageError(error))
                {
                    Console.Error.WriteLine("Could not remove the temporary settings and log directory.");
                }
            }
        }
    }

    private static void CheckInputReceiverArgument()
    {
        using var error = new StringWriter();
        TextWriter original = Console.Error;
        int exitCode;
        try
        {
            Console.SetError(error);
            exitCode = Main(["--input-receiver", "unused", "4294967296"]);
        }
        finally { Console.SetError(original); }
        Expect(exitCode == 2 && error.ToString().StartsWith("Invalid --input-receiver tag:", StringComparison.Ordinal),
            "An invalid receiver tag did not return a clear usage error.");
        Console.WriteLine("Input receiver: invalid tag returns exit 2 with a usage error.");
    }

    private static void Expect(bool result, string description)
    {
        if (!result)
            throw new InvalidOperationException(description);
    }

    private static void CheckMacroSearch()
    {
        var macro = new MacroRecipe
        {
            Name = "日报流程",
            Steps = [new MacroStep { Kind = ActionKind.Wait, Units = 250 },
                new MacroStep { Kind = ActionKind.Keys, Key = Keys.Enter }],
        };
        Expect(MacroPage.MatchesFilter(macro, "日报"), "Macro name search failed.");
        Expect(MacroPage.MatchesFilter(macro, "等待"), "Macro action search failed.");
        Expect(MacroPage.MatchesFilter(macro, "250"), "Macro detail search failed.");
        Expect(!MacroPage.MatchesFilter(macro, "不存在"), "Macro search returned a false positive.");
        Expect(MacroPage.MatchesFilter(macro, " "), "Blank macro search should match all.");
    }

    private static void CheckCommandSearch()
    {
        var command = new CommandEntry
        {
            Name = "清理缓存", Driver = CommandDriver.PowerShell7, Destination = "demo-host",
            Script = @"Get-ChildItem -Path C:\Temp",
        };
        Expect(CommandPage.MatchesFilter(command, "缓存"), "Command name search failed.");
        Expect(CommandPage.MatchesFilter(command, "demo-host"), "Command destination search failed.");
        Expect(CommandPage.MatchesFilter(command, "ChildItem"), "Command content search failed.");
        Expect(CommandPage.MatchesFilter(command, "PowerShell7"), "Command driver search failed.");
        Expect(!CommandPage.MatchesFilter(command, "不存在"), "Command search returned a false positive.");
    }

    private static void CheckMacroPreflight()
    {
        var macro = new MacroRecipe
        {
            Name = "窗口动作",
            Steps =
            [
                new MacroStep { Kind = ActionKind.Click, Coordinate = ClickCoordinate.TargetWindow, X = 12, Y = 18 },
                new MacroStep { Kind = ActionKind.Launch, Executable = @"C:\Windows\notepad.exe" },
            ],
        };
        var issues = MacroRuntimeManager.Diagnose(macro, new InputTarget(IntPtr.Zero, 0));
        Expect(issues.Any(issue => issue.Contains("目标窗口")), "Preflight missed a missing target window.");
        var broken = new MacroRecipe
        {
            Name = "缺少应用",
            Steps = [new MacroStep { Kind = ActionKind.Launch, Executable = @"C:\does-not-exist\InputTool.exe" }],
        };
        Expect(MacroRuntimeManager.Diagnose(broken, new InputTarget(IntPtr.Zero, 0))
            .Any(issue => issue.Contains("找不到要启动")), "Preflight missed a missing application.");
        var portable = MacroCode.ReadMacro(MacroCode.Write(macro));
        Expect(portable.Steps[0].Coordinate == ClickCoordinate.TargetWindow,
            "Window-relative click coordinate did not round-trip.");
        var desktopMacro = new MacroRecipe
        {
            Name = "桌面点击",
            Steps = [new MacroStep { Kind = ActionKind.Click, Coordinate = ClickCoordinate.Screen, X = 10, Y = 10 }],
        };
        Expect(!MacroRuntimeManager.NeedsInitialTarget(desktopMacro) &&
            MacroRuntimeManager.Diagnose(desktopMacro, new InputTarget(IntPtr.Zero, 0)).Count == 0,
            "Screen-coordinate desktop macro still required a selected window.");
    }

    private static void CheckActionCatalogAndHistory()
    {
        Expect(ActionCatalog.Descriptors.Count == Enum.GetValues(typeof(ActionKind)).Length,
            "Action catalog does not cover every action.");
        string folder = Path.Combine(Path.GetTempPath(), "InputToolbox.History." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new RunHistoryStore(folder);
            Expect(store.Save([new RunHistoryEntry { StartedLocal = DateTime.Now, Report = "示例运行" }]),
                "Run history did not save.");
            Expect(store.Load().Single().Report == "示例运行", "Run history did not reload.");
            int originalLimit = AppSettings.Current.HistoryLimit;
            try
            {
                var entries = Enumerable.Range(0, 25).Select(index => new RunHistoryEntry
                {
                    StartedLocal = DateTime.Now.AddMinutes(index), Report = $"历史 {index}",
                }).ToArray();
                Expect(store.Save(entries), "History limit fixture did not save.");
                AppSettings.Current.HistoryLimit = 20;
                Expect(store.Load().Count == 20 && store.Load().First().Report == "历史 5",
                    "History store did not preserve the newest entries under a reduced limit.");
            }
            finally { AppSettings.Current.HistoryLimit = originalLimit; }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static MacroStep Delay(int amount) => new() { Kind = ActionKind.Wait, Units = amount };
    private static MacroStep StartLoop(int count) => new() { Kind = ActionKind.LoopStart, Repetitions = count };
    private static MacroStep EndLoop() => new() { Kind = ActionKind.LoopEnd };

    private static void CheckLoops()
    {
        var recipe = new MacroRecipe { Name = "nested", Steps = [StartLoop(3), StartLoop(2), Delay(1), EndLoop(), Delay(4), EndLoop()] };
        Expect(recipe.Validate() is null, "The nested loop should validate.");
        var cursor = new StepCursor(recipe.Steps);
        var output = new List<int>();
        while (!cursor.Done)
        {
            Expect(cursor.Completed < 30, "The loop should terminate.");
            if (cursor.Current.Kind == ActionKind.Wait)
                output.Add(cursor.Current.Duration);
            cursor.Advance();
        }
        Expect(output.SequenceEqual(new[] { 1, 1, 4, 1, 1, 4, 1, 1, 4 }), "Nested loop order changed.");
        recipe.Steps.RemoveAt(recipe.Steps.Count - 1);
        Expect(recipe.Validate() is not null, "Unmatched loop was accepted.");
        recipe.Steps = [StartLoop(100000), EndLoop()];
        Expect(recipe.Validate() is not null, "An empty loop was accepted.");
    }

    private static void CheckClocks()
    {
        var clock = new MacroClock(new ClockSettings(), 0);
        for (int i = 0; i < 36_000; i++)
        {
            clock.Wait(100);
            long due = (i + 1) * 100L;
            clock.Tick(due + i % 9);
            Expect(clock.Due == due && clock.LateBy < 9, "Polling jitter accumulated into the schedule.");
        }
        clock.Tick(3_601_000);
        clock.Wait(100);
        Expect(clock.Due >= 3_601_090, "A slow action consumed the next explicit delay.");
        clock.Tick(3_605_000);
        Expect(clock.Error is not null, "A long host pause should stop the run.");

        var frames = new MacroClock(new ClockSettings { Kind = ClockKind.Frames, Rate = 60 }, 0);
        frames.Wait(12);
        frames.Tick(200);
        Expect(Math.Abs(frames.Position - frames.Due) < 0.0001, "Frame conversion is wrong.");
        var ticks = new MacroClock(new ClockSettings { Kind = ClockKind.Ticks, Rate = 123.5 }, 0);
        ticks.Tick(1000);
        Expect(ticks.Position == 123.5, "Tick conversion is wrong.");

        var counter = new MacroClock(new ClockSettings { Kind = ClockKind.CounterFile }, 0);
        long baseline = long.MaxValue - 100;
        counter.Tick(0, baseline);
        counter.Wait(4);
        counter.Tick(10, baseline + 3);
        Expect(counter.Ready && counter.Position < counter.Due, "External clock ran ahead.");
        counter.Tick(20, baseline + 4);
        Expect(counter.Position == counter.Due, "External clock lost tick precision.");
        counter.Tick(30, baseline + 3);
        Expect(counter.Error is not null, "A counter rollback should stop the run.");

        counter = new MacroClock(new ClockSettings { Kind = ClockKind.CounterFile }, 0);
        for (int i = 0; i <= 8; i++)
            counter.Tick(i * 500L, baseline);
        Expect(counter.Error is not null, "A stalled external clock should fail.");
    }

    private static void CheckLibraryAndCode()
    {
        string directory = Path.Combine(Path.GetTempPath(), "KeyboardTyper-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var legacyPath = Path.Combine(directory, "macros.v1");
        var currentPath = Path.Combine(directory, "macros.v2");
        try
        {
            byte[] legacy = Encoding.UTF8.GetBytes(
                "[{\"Id\":\"55ca7867-93e1-4fb0-84c0-fc3db36562e3\",\"Name\":\"旧宏\",\"Steps\":[{\"Kind\":0,\"Text\":\"测试🔑\"},{\"Kind\":3,\"Milliseconds\":80}]}]");
            byte[] protectedLegacy = ProtectedData.Protect(legacy, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(legacyPath, protectedLegacy);
            var store = new MacroLibrary(directory);
            var workspace = store.Load();
            var scheme = workspace.Schemes.Single();
            var macro = scheme.Macros.Single();
            Expect(macro.Steps[0].Text == "测试🔑" && macro.Steps[1].Duration == 80, "Legacy migration lost data.");
            macro.Timing = new ClockSettings { Kind = ClockKind.Frames, Rate = 59.94 };
            macro.Trigger = new MacroTrigger { Kind = TriggerKind.Interval, Seconds = 30, TargetExe = "notepad.exe" };
            macro.Steps.Add(new MacroStep { Kind = ActionKind.Launch, Executable = @"C:\Windows\notepad.exe" });
            macro.Steps.Add(new MacroStep { Kind = ActionKind.Ai, Model = "test", Prompt = "synthetic", Variable = "answer" });
            macro.Steps.Add(new MacroStep { Kind = ActionKind.Text, Variable = "answer" });
            var isolated = new MacroScheme { Name = "独立方案", Macros = [] };
            workspace.Schemes.Add(isolated);
            workspace.ActiveScheme = isolated.Id;

            string json = MacroCode.Write(scheme);
            var copy = MacroCode.ReadScheme(json);
            Expect(copy.Name == scheme.Name && copy.Macros.Single().Timing!.Rate == 59.94 &&
                copy.Macros.Single().Trigger!.TargetExe == "notepad.exe" &&
                copy.Macros.Single().Steps.Select(step => step.Kind).SequenceEqual(macro.Steps.Select(step => step.Kind)),
                "Scheme code did not preserve macro settings and action order.");
            var single = MacroCode.ReadMacro(MacroCode.Write(macro));
            Expect(single.Steps.Last().Variable == "answer" && single.Steps[1].Duration == 80, "Macro code lost a legacy delay or variable.");
            try
            {
                MacroCode.ReadMacro("{\"version\":1,\"macro\":{\"name\":\"invalid\",\"steps\":[{\"type\":\"LoopEnd\"}]}}");
                Expect(false, "An unpaired loop in code was accepted.");
            }
            catch (FormatException) { }

            Expect(store.TrySave(workspace), "Encrypted workspace save failed.");
            var saved = store.Load();
            Expect(saved.ActiveScheme == isolated.Id && saved.Schemes[0].Macros.Count == 1 && saved.Schemes[1].Macros.Count == 0,
                "Workspace settings crossed scheme boundaries.");
            Expect(File.ReadAllBytes(legacyPath).SequenceEqual(protectedLegacy), "Migration changed the legacy file.");
            workspace.ActiveScheme = scheme.Id;
            Expect(store.TrySave(workspace) && store.Load().ActiveScheme == scheme.Id, "Atomic update failed.");
            File.WriteAllBytes(currentPath, new byte[] { 1, 2, 3 });
            store.Load();
            Expect(store.ReadFailed && !store.TrySave(workspace) && File.ReadAllBytes(currentPath).Length == 3,
                "A damaged encrypted file must be preserved.");
        }
        finally
        {
            File.Delete(legacyPath);
            File.Delete(currentPath);
            File.Delete(currentPath + ".tmp");
            Directory.Delete(directory);
        }
    }

    private static async Task CheckAi()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var url = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/api/generate");
            var server = Reply(listener, "200 OK", "{\"response\":\"生成的文字\",\"done\":true}");
            Expect(await OllamaClient.Generate("qa-model", "test prompt", CancellationToken.None, url) == "生成的文字",
                "A valid Ollama response was rejected.");
            await server;

            var accepted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            server = Reply(listener, "", "", accepted, release.Task);
            Task<string> running = OllamaClient.Generate("qa-model", "test prompt", cancel.Token, url);
            try
            {
                Expect(await Task.WhenAny(accepted.Task, Task.Delay(3000)) == accepted.Task, "The cancellation request never entered the fixture.");
                cancel.Cancel();
                await running;
                Expect(false, "Cancelled AI request was treated as success.");
            }
            catch (OperationCanceledException) { }
            finally
            {
                release.TrySetResult(true);
                if (accepted.Task.IsCompleted)
                    await server;
            }

            server = Reply(listener, "503 Service Unavailable", "{}");
            try
            {
                await OllamaClient.Generate("qa-model", "test prompt", CancellationToken.None, url);
                Expect(false, "An upstream HTTP error was treated as success.");
            }
            catch (HttpRequestException) { }
            await server;

            server = Reply(listener, "200 OK", "{\"response\":\"partial\",\"done\":false}");
            try
            {
                await OllamaClient.Generate("qa-model", "test prompt", CancellationToken.None, url);
                Expect(false, "An unfinished AI result was accepted.");
            }
            catch (InvalidDataException) { }
            await server;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static async Task Reply(TcpListener listener, string status, string response,
        TaskCompletionSource<bool>? accepted = null, Task? hold = null)
    {
        using var client = await listener.AcceptTcpClientAsync();
        using var connection = client.GetStream();
        using var reader = new StreamReader(connection, Encoding.UTF8, false, 1024, true);
        string? path = await reader.ReadLineAsync();
        int length = 0;
        while (await reader.ReadLineAsync() is string header && header.Length > 0)
        {
            if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                length = int.Parse(header.Substring("Content-Length:".Length));
            if (header.StartsWith("Expect: 100-continue", StringComparison.OrdinalIgnoreCase))
                await Write(connection, Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n"));
        }
        var body = new char[length];
        await reader.ReadBlockAsync(body, 0, body.Length);
        string request = new(body);
        Expect(path is not null && path.StartsWith("POST /api/generate ", StringComparison.Ordinal) &&
            request.Contains("\"model\":\"qa-model\"") && request.Contains("\"prompt\":\"test prompt\"") &&
            request.Contains("\"stream\":false"), "Unexpected local AI request.");
        if (hold is not null)
        {
            accepted?.TrySetResult(true);
            await hold;
            return;
        }
        var data = Encoding.UTF8.GetBytes(response);
        await Write(connection, Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: application/json\r\n" +
            $"Content-Length: {data.Length}\r\nConnection: close\r\n\r\n"));
        await Write(connection, data);
    }

    private static Task Write(NetworkStream network, byte[] bytes) => network.WriteAsync(bytes, 0, bytes.Length);

    private static void CheckTimelineLayout()
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var timelineType = typeof(MacroTimeline);
        var boundsOf = timelineType.GetMethod("StepBounds", instance)!;
        var rangeOf = timelineType.GetMethod("StepRange", instance)!;
        using var timeline = new MacroTimeline { Width = 900, Height = 300 };
        timeline.ShowSteps(
            [Delay(1000), new MacroStep { Kind = ActionKind.Keys, Key = Keys.A, Hold = 100, Repeat = 1 }, Delay(500)],
            -1, "ms");
        var spans = Enumerable.Range(0, 3)
            .Select(index => ((long Start, long End))rangeOf.Invoke(timeline, [index])!).ToArray();
        Expect(spans.SequenceEqual(new[] { (0L, 1000L), (1000L, 1100L), (1100L, 1600L) }),
            "Timeline ranges are not cumulative durations: " + string.Join(", ", spans));
        var widths = Enumerable.Range(0, 3)
            .Select(index => ((Rectangle)boundsOf.Invoke(timeline, [index])!).Width).ToArray();
        Expect(widths.SequenceEqual([250, 72, 125]),
            "Timeline block widths do not follow duration at 100%: " + string.Join(", ", widths));
        var lefts = Enumerable.Range(0, 3)
            .Select(index => ((Rectangle)boundsOf.Invoke(timeline, [index])!).Left).ToArray();
        Expect(lefts[0] < lefts[1] && lefts[1] < lefts[2], "Timeline blocks are not laid out left to right.");
        Console.WriteLine($"Timeline layout: widths {string.Join("/", widths)} at 100%");

        timeline.ZoomPercent = 200;
        var zoomed = Enumerable.Range(0, 3)
            .Select(index => ((Rectangle)boundsOf.Invoke(timeline, [index])!).Width).ToArray();
        Expect(zoomed.SequenceEqual([500, 72, 250]),
            "Timeline blocks do not scale with zoom: " + string.Join(", ", zoomed));
        Console.WriteLine("Timeline layout: zoom 200% doubles wide blocks, keeps the minimum width");
        timeline.ZoomPercent = 100;

        timeline.ShowSteps([Delay(100), Delay(100)], -1, "ms");
        var stackedA = (Rectangle)boundsOf.Invoke(timeline, [0])!;
        var stackedB = (Rectangle)boundsOf.Invoke(timeline, [1])!;
        Expect(!stackedA.IsEmpty && !stackedB.IsEmpty && stackedA.Top != stackedB.Top,
            "Two overlapping blocks shared one track row.");
        timeline.ShowSteps([Delay(40), Delay(40), Delay(40), Delay(40)], -1, "ms");
        Expect(((Rectangle)boundsOf.Invoke(timeline, [3])!).IsEmpty,
            "A fourth overlapping block should overflow its track, not draw over the others.");
        Console.WriteLine("Timeline layout: same-track blocks stack, excess blocks overflow");

        var frames = new ClockSettings { Kind = ClockKind.Frames, Rate = 60 };
        var clockWait = new MacroStep { Kind = ActionKind.Wait, Units = 12, Unit = TimeUnit.Clock };
        Expect(clockWait.EstimateMs(frames) == 200, "12 frames at 60 Hz did not estimate 200 ms.");
        Expect(clockWait.EstimateMs(null) == MacroStep.UnknownDuration,
            "A clock duration without clock settings must be unknown.");
        var clock = new MacroClock(frames, 0);
        clock.Wait(12);
        clock.Tick(200, null, false, DateTime.UtcNow.AddMilliseconds(200));
        Expect(clock.Ready && clock.Position >= clock.Due,
            "MacroClock did not consume the 12-unit wait that EstimateMs turned into 200 ms.");
        timeline.ShowSteps([clockWait], -1, "ms", frames);
        var clockRange = ((long Start, long End))rangeOf.Invoke(timeline, [0])!;
        Expect(clockRange == (0L, 200L), "A clock-unit block did not use the clock conversion for its width.");
        Console.WriteLine("Timeline layout: 12 frames @60Hz = 200 ms, matching MacroClock");

        var group = new MacroStep
        {
            Kind = ActionKind.Parallel,
            Lanes = new List<List<MacroStep>> { new() { Delay(100) }, new() { Delay(200), Delay(50) } },
        };
        Expect(group.EstimateMs(null) == 250, "A parallel group should estimate its longest lane.");
        Expect(group.Description.EndsWith("250 ms", StringComparison.Ordinal),
            "The parallel summary does not reuse EstimateMs: " + group.Description);
        var uncertain = new MacroStep
        {
            Kind = ActionKind.Parallel,
            Lanes = new List<List<MacroStep>> { new() { new MacroStep { Kind = ActionKind.Wait, Units = 5, Unit = TimeUnit.Clock } } },
        };
        Expect(uncertain.EstimateMs(null) == MacroStep.UnknownDuration && uncertain.Description.EndsWith("?", StringComparison.Ordinal),
            "A parallel lane with an unknown clock duration must stay unknown: " + uncertain.Description);
        var launch = new MacroStep { Kind = ActionKind.Launch, Executable = @"C:\Windows\notepad.exe" };
        var ai = new MacroStep
        {
            Kind = ActionKind.Ai, Variable = "answer", Model = "qa-model", Prompt = "test prompt",
        };
        Expect(launch.EstimateMs(null) == MacroStep.UnknownDuration &&
            ai.EstimateMs(null) == MacroStep.UnknownDuration,
            "Launch and AI actions must report an unknown duration.");
        var mixed = new MacroStep
        {
            Kind = ActionKind.Parallel,
            Lanes = new List<List<MacroStep>> { new() { launch }, new() { Delay(100) } },
        };
        Expect(mixed.EstimateMs(null) == MacroStep.UnknownDuration &&
            mixed.Description.IndexOf("?", StringComparison.Ordinal) >= 0,
            "A parallel lane with a launch action must stay unknown: " + mixed.Description);
        Console.WriteLine("Timeline layout: parallel summary reuses EstimateMs");

        var resized = new List<(int Index, long Ms)>();
        timeline.ResizeRequested += (index, ms) => resized.Add((index, ms));
        timeline.ShowSteps([Delay(1000)], -1, "ms");
        var block = (Rectangle)boundsOf.Invoke(timeline, [0])!;
        var down = timelineType.GetMethod("OnMouseDown", instance)!;
        var mouseMove = timelineType.GetMethod("OnMouseMove", instance)!;
        var up = timelineType.GetMethod("OnMouseUp", instance)!;
        down.Invoke(timeline, [new MouseEventArgs(MouseButtons.Left, 1, block.Right - 2, block.Top + 4, 0)]);
        mouseMove.Invoke(timeline, [new MouseEventArgs(MouseButtons.Left, 0, block.Right + 48, block.Top + 4, 0)]);
        up.Invoke(timeline, [new MouseEventArgs(MouseButtons.Left, 1, block.Right + 48, block.Top + 4, 0)]);
        Expect(resized.Count == 1 && resized[0].Index == 0 && Math.Abs(resized[0].Ms - 1200) <= 4,
            "Dragging the right edge did not request the expected duration: " +
            string.Join(", ", resized.Select(item => $"{item.Index}:{item.Ms}")));
        Console.WriteLine($"Timeline layout: right-edge drag requests {resized[0].Ms} ms for a 1000 ms block");

        string folder = Path.Combine(Path.GetTempPath(), "KeyboardTyper-resize-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new MacroLibrary(folder);
            var repeated = new MacroStep { Kind = ActionKind.Keys, Key = Keys.A, Repeat = 3, Interval = 100, Hold = 50 };
            Expect(store.TrySave(MacroWorkspace.Create([new MacroRecipe { Name = "Resize", Steps = [Delay(1000), repeated] }])),
                "Could not seed the resize fixture.");
            using var editor = new MacroPage(store);
            var resizeStep = typeof(MacroPage).GetMethod("ResizeStep", instance)!;
            var list = (List<MacroStep>)typeof(MacroPage).GetField("steps", instance)!.GetValue(editor)!;
            var before = list[0];
            resizeStep.Invoke(editor, [0, 400L]);
            Expect(list.Count == 2 && !ReferenceEquals(list[0], before) && list[0].Duration == 400 && before.Duration == 1000,
                "Resizing must replace the step object (undo snapshots are shallow) and leave the old value intact.");
            Console.WriteLine("Timeline layout: resizing replaces the step for undo");
            resizeStep.Invoke(editor, [1, 950L]);
            Expect(list[1].Hold == 250 && list[1].Repeat == 3 && list[1].Interval == 100 && list[1].EstimateMs(null) == 950,
                "Resizing a repeated action must divide the remaining duration among its repetitions.");
        }
        finally
        {
            File.Delete(Path.Combine(folder, "macros.v2"));
            Directory.Delete(folder);
        }
    }

    private static void CheckTimelineInsertion()
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var timelineType = typeof(MacroTimeline);
        var insertionOf = timelineType.GetMethod("InsertionAtX", instance)!;
        using var timeline = new MacroTimeline { Width = 900, Height = 300 };
        int At(int x) => (int)insertionOf.Invoke(timeline, [x])!;
        timeline.ShowSteps([Delay(1000), Delay(500), Delay(500)], -1, "ms");
        Expect(At(105) == 0, "The left edge of the first block should insert at slot 0.");
        Expect(At(235) == 1, "A drop just inside the second half of block 1 should insert after it.");
        Expect(At(355) == 1, "A drop exactly on a boundary should choose the later slot.");
        Expect(At(443) == 2, "A drop inside block 2 should insert at slot 2.");
        Expect(At(900) == 3, "A drop beyond the content should append at the end.");
        Expect(At(80) == 0, "A drop left of the gutter should insert at the start.");
        Console.WriteLine("Timeline insertion: boundaries map by time, not by fixed cell");
        timeline.ShowSteps([], -1, "ms");
        Expect(At(400) == 0, "An empty timeline should always insert at slot 0.");

        var slowClock = new ClockSettings { Kind = ClockKind.Ticks, Rate = 0.01 };
        var longWait = new MacroStep { Kind = ActionKind.Wait, Unit = TimeUnit.Clock, Milliseconds = 86_400_000 };
        timeline.ShowSteps([longWait, longWait], -1, slowClock.Unit, slowClock);
        timeline.ZoomPercent = 200;
        Rectangle firstLong = timeline.StepBounds(0);
        Rectangle secondLong = timeline.StepBounds(1);
        Expect(firstLong.Width > 72 && secondLong.Left > firstLong.Left && secondLong.Right > secondLong.Left &&
            timeline.StepRange(1) == (8_640_000_000_000L, 17_280_000_000_000L),
            "Valid long clock durations overflowed the timeline pixel coordinates or changed the represented time.");
    }

    private static void CheckTimelineDrop()
    {
        using var timeline = new MacroTimeline { Width = 750, Height = 280 };
        timeline.ShowSteps([Delay(50), Delay(100), Delay(250)], -1, "ms");
        var drop = typeof(MacroTimeline).GetMethod("OnDragDrop", BindingFlags.NonPublic | BindingFlags.Instance)!;
        (int From, int To)? moved = null;
        (ActionKind Kind, int At)? added = null;
        timeline.MoveRequested += (from, to) => moved = (from, to);
        timeline.AddRequested += (kind, insertion) => added = (kind, insertion);

        var tail = timeline.PointToScreen(new Point(746, 60));
        drop.Invoke(timeline, [new DragEventArgs(new DataObject(0), 0, tail.X, tail.Y,
            DragDropEffects.Move, DragDropEffects.Move)]);
        Expect(moved == (0, 2), "Moving a card to the right did not account for the card being removed.");
        var first = timeline.PointToScreen(new Point(110, 60));
        drop.Invoke(timeline, [new DragEventArgs(new DataObject(ActionKind.Launch), 0, first.X, first.Y,
            DragDropEffects.Copy, DragDropEffects.Copy)]);
        Expect(added == (ActionKind.Launch, 0), "Dropping a palette action did not preserve its type and insertion slot.");

        timeline.ShowSteps([TextStep("A"), TextStep("B"), TextStep("C")], -1, "ms");
        Rectangle middle = timeline.StepBounds(1);
        var beforeMiddle = timeline.PointToScreen(new Point(middle.Left + 6, middle.Top + 4));
        drop.Invoke(timeline, [new DragEventArgs(new DataObject(2), 0, beforeMiddle.X, beforeMiddle.Y,
            DragDropEffects.Move, DragDropEffects.Move)]);
        Expect(moved == (2, 1), "Dragging between same-moment actions ignored the target row.");
    }

    private static void CheckSequenceEditing()
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        using var sequence = new MacroSequence { Width = 520, Height = 280 };
        sequence.ShowSteps([Delay(50), Delay(100), Delay(250), Delay(180)], -1, "ms");
        var drop = typeof(MacroSequence).GetMethod("OnDragDrop", instance)!;
        var cardBounds = typeof(MacroSequence).GetMethod("CardBounds", instance)!;
        Rectangle first = (Rectangle)cardBounds.Invoke(sequence, [0])!;
        Rectangle last = (Rectangle)cardBounds.Invoke(sequence, [3])!;
        Expect(last.Top > first.Top, "Sequence cards should wrap with a narrow board.");
        (int From, int To)? move = null;
        sequence.MoveRequested += (from, to) => move = (from, to);
        Point point = sequence.PointToScreen(new Point(last.Right - 4, last.Top + 7));
        drop.Invoke(sequence, [new DragEventArgs(new DataObject(0), 0, point.X, point.Y,
            DragDropEffects.Move, DragDropEffects.Move)]);
        Expect(move == (0, 3), "A drop on the second row did not adjust the insertion index.");

        string folder = Path.Combine(Path.GetTempPath(), "KeyboardTyper-editor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new MacroLibrary(folder);
            var saved = new MacroRecipe { Name = "Editor fixture", Steps = [Delay(100), Delay(200)] };
            Expect(store.TrySave(MacroWorkspace.Create([saved])), "Could not seed editor state.");
            using var editor = new MacroPage(store);
            var editorType = typeof(MacroPage);
            editorType.GetMethod("Select", instance)!.Invoke(editor, [0]);
            var number = (NumericUpDown)editorType.GetField("inlineValue", instance)!.GetValue(editor)!;
            number.Text = "750";
            editorType.GetMethod("ApplyInline", instance)!.Invoke(editor, null);
            Expect(editor.Current.Steps[0].Duration == 750 && store.Load().Schemes[0].Macros[0].Steps[0].Duration == 100,
                "Inline delay did not apply to the draft, or it changed saved data.");
            Expect(editor.HandleEditorKey(Keys.Control | Keys.Z) && editor.Current.Steps[0].Duration == 100,
                "Undo did not restore the previous delay.");
            var state = (Label)editorType.GetField("state", instance)!.GetValue(editor)!;
            Expect(state.Text == "已保存", "Undoing back to saved steps still marks the draft as edited.");
            Expect(editor.HandleEditorKey(Keys.Control | Keys.Y) && editor.Current.Steps[0].Duration == 750,
                "Redo did not restore the edit.");
            Expect(editor.HandleEditorKey(Keys.Control | Keys.D) && editor.Current.Steps[1].Duration == 750 &&
                editor.Current.Steps.Count == 3, "Duplicate did not insert after the current card.");
            editorType.GetMethod("MoveStep", instance)!.Invoke(editor, [2, 0]);
            Expect(editor.Current.Steps.Select(step => step.Duration).SequenceEqual(new[] { 200, 750, 750 }),
                "Reordering the editor changed step contents.");
        }
        finally
        {
            File.Delete(Path.Combine(folder, "macros.v2"));
            Directory.Delete(folder);
        }
    }

    private static void CheckParallelEditing()
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        using var dialog = new ParallelGroupDialog(null, "ms");
        Expect(dialog.Lanes.Count == 2, "A new parallel group should start with two lanes.");
        dialog.AddLane();
        Expect(dialog.Lanes.Count == 3, "Adding a lane did not produce three lanes.");
        dialog.AppendStep(0, new MacroStep { Kind = ActionKind.Wait, Milliseconds = 100 });
        dialog.AppendStep(1, new MacroStep { Kind = ActionKind.Keys, Key = Keys.A });
        dialog.AppendStep(2, new MacroStep { Kind = ActionKind.Text, Text = "并行" });
        var group = dialog.BuildGroup();
        Expect(group.Lanes is { Count: 3 } && group.Lanes[0][0].Kind == ActionKind.Wait,
            "The built group lost lane content or lane count.");
        Expect(ParallelGroupDialog.ValidateGroup(group) is null,
            "A 3-lane group with one step per lane should pass the recipe validator.");
        Console.WriteLine("Parallel editing: 3 lanes, one step each, pass MacroRecipe.Validate");

        var recipe = new MacroRecipe { Name = "并行往返", Steps = [group] };
        string source = MacroCode.Write(recipe);
        MacroRecipe back = MacroCode.ReadMacro(source);
        Expect(back.Validate() is null, "The written parallel recipe does not read back as valid.");
        Expect(back.Steps[0].Lanes is { Count: 3 } && back.Steps[0].Lanes!.All(lane => lane.Count == 1),
            "MacroCode round-trip changed the lane layout.");
        Expect(back.Steps[0].Lanes![2][0].Text == "并行", "MacroCode round-trip changed lane text.");
        Console.WriteLine("Parallel editing: MacroCode write/read keeps 3 lanes and their text");

        dialog.RemoveLane();
        dialog.RemoveLane();
        Expect(dialog.Lanes.Count == 1, "Removing lanes should leave the last lane visible for validation.");
        string? error = ParallelGroupDialog.ValidateGroup(dialog.BuildGroup());
        Expect(error is not null && error.Contains("2–8 条轨"), "One lane should be rejected with the 2–8 lane message.");
        Console.WriteLine($"Parallel editing: 1 lane rejected with \"{error}\"");

        var save = typeof(ParallelGroupDialog).GetMethod("Save", instance)!;
        save.Invoke(dialog, null);
        var hintLabel = (Label)typeof(ParallelGroupDialog).GetField("hint", instance)!.GetValue(dialog)!;
        Expect(dialog.DialogResult != DialogResult.OK && dialog.Result is null,
            "Saving a one-lane group must keep the dialog open.");
        Expect(hintLabel.Text.Contains("2–8 条轨") && hintLabel.ForeColor == Theme.Danger,
            "The lane validation error should be shown in red inside the dialog.");
        Console.WriteLine("Parallel editing: saving 1 lane stays open with a red error");
        dialog.AddLane();
        dialog.AppendStep(1, new MacroStep { Kind = ActionKind.Keys, Key = Keys.B });
        save.Invoke(dialog, null);
        Expect(dialog.DialogResult == DialogResult.OK && dialog.Result is { Kind: ActionKind.Parallel },
            "A valid two-lane group should close the dialog with a Parallel step.");
        Console.WriteLine("Parallel editing: saving a valid 2-lane group returns a Parallel step");

        using var selectionDialog = new ParallelGroupDialog(null, "ms");
        selectionDialog.AppendStep(0, Delay(100));
        selectionDialog.AppendStep(0, Delay(200));
        var stepList = (ListBox)typeof(ParallelGroupDialog).GetField("stepList", instance)!.GetValue(selectionDialog)!;
        var up = (Button)typeof(ParallelGroupDialog).GetField("up", instance)!.GetValue(selectionDialog)!;
        var down = (Button)typeof(ParallelGroupDialog).GetField("down", instance)!.GetValue(selectionDialog)!;
        stepList.SelectedIndex = 1;
        Expect(up.Enabled && !down.Enabled, "Selecting the last lane action did not update its move buttons.");

        string folder = Path.Combine(Path.GetTempPath(), "KeyboardTyper-parallel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new MacroLibrary(folder);
            var seeded = new MacroRecipe { Name = "Parallel fixture", Steps = [Delay(100)] };
            Expect(store.TrySave(MacroWorkspace.Create([seeded])), "Could not seed the palette fixture.");
            using var page = new MacroPage(store);
            var palette = (FlowLayoutPanel)typeof(MacroPage).GetField("palette", instance)!.GetValue(page)!;
            Expect(palette.Controls.OfType<Button>().Any(button => button.Text == "并行组"),
                "The palette still filters the parallel group entry.");
            Console.WriteLine("Parallel editing: palette offers 并行组 in the 流程 category");
        }
        finally
        {
            File.Delete(Path.Combine(folder, "macros.v2"));
            Directory.Delete(folder);
        }
    }

    private static void CheckEditorExecutionOrder()
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var pageType = typeof(MacroPage);
        var move = pageType.GetMethod("MoveStep", instance)!;
        var save = pageType.GetMethod("Save", instance)!;
        var timelineField = pageType.GetField("timeline", instance)!;
        var drop = typeof(MacroTimeline).GetMethod("OnDragDrop", instance)!;
        var bounds = typeof(MacroTimeline).GetMethod("StepBounds", instance)!;

        string folder = Path.Combine(Path.GetTempPath(), "KeyboardTyper-order-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new MacroLibrary(folder);
            Expect(store.TrySave(MacroWorkspace.Create([OrderFixture("Order fixture")])),
                "Could not seed the execution-order fixture.");
            using var editor = new MacroPage(store);
            move.Invoke(editor, [2, 0]);
            save.Invoke(editor, null);
            var order = ExecuteSteps(SavedRecipe(store, "Order fixture")).Select(step => step.Kind).ToArray();
            Expect(order.Length == 3, "Reordering in the editor changed the number of steps.");
            Expect(order.SequenceEqual([ActionKind.Keys, ActionKind.Wait, ActionKind.Text]),
                "The list order after MoveStep is not the order the executor runs.");
            Console.WriteLine("Editor order: " + string.Join(", ", order));
        }
        finally
        {
            File.Delete(Path.Combine(folder, "macros.v2"));
            Directory.Delete(folder);
        }

        folder = Path.Combine(Path.GetTempPath(), "KeyboardTyper-order-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new MacroLibrary(folder);
            Expect(store.TrySave(MacroWorkspace.Create([OrderFixture("Timeline order")])),
                "Could not seed the timeline-order fixture.");
            using var editor = new MacroPage(store);
            var timeline = (MacroTimeline)timelineField.GetValue(editor)!;
            Point target = timeline.PointToScreen(new Point(4000, 60));
            drop.Invoke(timeline, [new DragEventArgs(new DataObject(0), 0, target.X, target.Y,
                DragDropEffects.Move, DragDropEffects.Move)]);
            save.Invoke(editor, null);
            var order = ExecuteSteps(SavedRecipe(store, "Timeline order")).Select(step => step.Kind).ToArray();
            Expect(order.SequenceEqual([ActionKind.Text, ActionKind.Keys, ActionKind.Wait]),
                "Dragging the first card to the end did not move it to the end of the execution order.");
            Console.WriteLine("Timeline drop order: " + string.Join(", ", order));
        }
        finally
        {
            File.Delete(Path.Combine(folder, "macros.v2"));
            Directory.Delete(folder);
        }

        folder = Path.Combine(Path.GetTempPath(), "KeyboardTyper-order-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new MacroLibrary(folder);
            var fixture = new MacroRecipe { Name = "Same moment", Steps = [TextStep("A"), TextStep("B")] };
            Expect(store.TrySave(MacroWorkspace.Create([fixture])), "Could not seed the same-moment fixture.");
            using var editor = new MacroPage(store);
            move.Invoke(editor, [1, 0]);
            var timeline = (MacroTimeline)timelineField.GetValue(editor)!;
            // Both cards are zero-length and share Left; the row (Top) is what
            // shows which one is painted first. Sorting by Left would be vacuous.
            var visual = Enumerable.Range(0, 2)
                .OrderBy(index => ((Rectangle)bounds.Invoke(timeline, [index])!).Top).ToArray();
            Expect(visual.SequenceEqual([0, 1]), "Two same-moment cards are drawn out of execution order.");
            var texts = ExecuteSteps(editor.Current).Select(step => step.Text).ToArray();
            Expect(texts.SequenceEqual(["B", "A"]), "Swapping same-moment cards did not change the execution order.");
            Console.WriteLine("Same-moment order: " + string.Join(", ", texts));
        }
        finally
        {
            File.Delete(Path.Combine(folder, "macros.v2"));
            Directory.Delete(folder);
        }
    }

    private static void CheckScratchText()
    {
        string folder = Path.Combine(Path.GetTempPath(), "KeyboardTyper-scratch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new MacroLibrary(folder);
            string original = "第一行" + Environment.NewLine + "第二行";
            string clipboard = original;
            bool unavailable = false;
            using var page = new MacroPage(store, () => unavailable
                ? throw new System.Runtime.InteropServices.ExternalException()
                : clipboard);
            string status = "";
            page.StatusChanged += message => status = message;
            page.PasteClipboard();
            var scratch = page.Scratch;
            Expect(scratch?.Steps.Single().Text == original &&
                store.Load().Schemes.Single().Macros.Count == 0, "Pasting must keep the exact text in memory only.");

            clipboard = "插入文本";
            Expect(page.InsertClipboardText(0) && ReferenceEquals(page.Scratch, scratch) &&
                page.Current.Steps.Count == 2 && page.Current.Steps[0].Text == clipboard,
                "Insertion into a temporary draft changed the quick-paste entry.");
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(MacroPage).GetMethod("RestoreHistory", instance)!.Invoke(page, [false]);
            typeof(MacroPage).GetMethod("Save", instance)!.Invoke(page, null);
            Expect(page.Scratch is null && SavedRecipe(store, "临时输入").Steps.Single().Text == original,
                "Saving did not persist the exact text or clear quick paste.");
            Expect(page.InsertClipboardText(0) && page.Current.Name == "临时输入" && page.Scratch is null &&
                page.Current.Steps.Count == 2 && page.Current.Steps[0].Text == clipboard,
                "Inserting clipboard text replaced or renamed the saved draft.");
            unavailable = true;
            Expect(!page.InsertClipboardText(0) && status == "暂时无法读取剪贴板，请重试。" &&
                page.Current.Steps.Count == 2, "An unavailable clipboard changed the draft.");
            page.SetRunning([page.Current.Id]);
            Expect(!page.InsertClipboardText(0) && status == "宏正在运行，暂不能修改动作。" &&
                page.Current.Steps.Count == 2, "Inserting clipboard text changed a running macro draft.");
            page.PasteClipboard();
            Expect(status == "宏正在运行，暂不能替换草稿。", "Replacing a running draft should explain why it is blocked.");
            Console.WriteLine("Scratch text: paste, save clears, insert keeps draft");
        }
        finally
        {
            File.Delete(Path.Combine(folder, "macros.v2"));
            Directory.Delete(folder);
        }
    }

    private static void CheckRunningIndicators()
    {
        string folder = Path.Combine(Path.GetTempPath(), "KeyboardTyper-indicators-" + Guid.NewGuid().ToString("N"));
        using var page = new MacroPage(new MacroLibrary(folder));
        var current = page.Current;
        var other = new MacroRecipe { Name = "后台宏" };
        var stop = (Button)typeof(MacroPage).GetField("stop", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
        page.SetRunning([current.Id, other.Id]);
        page.SetProgress(current.Id, 1, "第 2 步 · 键盘");
        page.SetProgress(other.Id, 2, "第 3 步 · 鼠标");
        Expect(page.RunProgress.Count == 2 && page.RunProgress[current.Id] == "第 2 步 · 键盘" &&
            page.RunProgress[other.Id] == "第 3 步 · 鼠标", "A background run lost its progress.");
        Expect(page.DetailText == "2 个宏运行中 · 第 2 步 · 键盘" && stop.Text == "全部停止（2）",
            "The status and stop button did not report both running macros.");
        Expect(MacroPage.MacroLabel(other, true).StartsWith("● ", StringComparison.Ordinal) &&
            !MacroPage.MacroLabel(other, false).Contains("●") && !MacroPage.MacroLabel(null, true).Contains("●"),
            "The running mark was missing or appeared on an inactive row.");
        page.SetRunning([other.Id]);
        Expect(page.RunProgress.Count == 1 && page.DetailText.StartsWith("另一个宏正在运行 · ", StringComparison.Ordinal),
            "Stopping the current run did not leave the other run visible.");
        page.SetRunning([]);
        Expect(page.RunProgress.Count == 0 && stop.Text == "全部停止", "Stopped runs left stale progress or button text.");
        Console.WriteLine("Running indicators: 2 runs tracked, detail and label prefer the running macro");
    }

    private static void CheckSchemeManage()
    {
        string folder = Path.Combine(Path.GetTempPath(), "KeyboardTyper-schemes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string workspaceFile = Path.Combine(folder, "macros.v2");
        try
        {
            var store = new MacroLibrary(folder);
            var first = new MacroScheme { Name = "方案 A", Macros = [OrderFixture("A1"), OrderFixture("A2")] };
            var second = new MacroScheme { Name = "方案 B", Macros = [OrderFixture("B1")] };
            Expect(store.TrySave(new MacroWorkspace { ActiveScheme = first.Id, Schemes = [first, second] }),
                "Could not seed the scheme fixture.");
            using var page = new MacroPage(store, () => "备用文字");
            Expect(page.RenameScheme("改过的方案", confirm: false), "The scheme rename failed.");
            var saved = store.Load();
            Expect(saved.ActiveScheme == first.Id && saved.Schemes[0].Id == first.Id &&
                saved.Schemes[0].Name == "改过的方案" && saved.Schemes[0].Macros.Select(macro => macro.Id)
                    .SequenceEqual(first.Macros.Select(macro => macro.Id)) &&
                saved.Schemes[1].Id == second.Id && saved.Schemes[1].Name == second.Name &&
                saved.Schemes[1].Macros.Single().Id == second.Macros[0].Id &&
                MacroPage.SchemeLabel(saved.Schemes[0]) == "改过的方案 · 2 个宏",
                "Rename changed a scheme ID or macro membership, or the count label is incorrect.");
            Expect(!page.RenameScheme(" ", confirm: false), "A blank scheme name was accepted.");

            string status = "";
            page.StatusChanged += message => status = message;
            page.PasteClipboard();
            var picker = (ComboBox)typeof(MacroPage).GetField("schemes", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(page)!;
            picker.SelectedIndex = 1;
            Expect(store.Load().ActiveScheme == second.Id && page.Scratch is null &&
                page.ArmedRecipes.Single().Id == second.Macros[0].Id && status.Contains("已切换到「方案 B」· 1 个宏"),
                "Switching schemes did not update the active scheme, trigger source or quick paste.");
            picker.SelectedIndex = 0;
            page.SetTriggersArmed(true);
            page.PasteClipboard();
            Expect(page.DeleteScheme(confirm: false), "Deleting the active scheme failed.");
            saved = store.Load();
            Expect(saved.Schemes.Count == 1 && saved.ActiveScheme == second.Id && !page.TriggersArmed &&
                page.Current.Id == second.Macros[0].Id && page.Scratch is null,
                "Deleting the active scheme did not disarm triggers and load the remaining draft.");
            byte[] before = File.ReadAllBytes(workspaceFile);
            Expect(!page.DeleteScheme(confirm: false) && store.Load().Schemes.Count == 1 &&
                before.SequenceEqual(File.ReadAllBytes(workspaceFile)), "Deleting the last scheme modified storage.");
            Console.WriteLine("Scheme manage: rename, count label, last-scheme guard");
        }
        finally
        {
            File.Delete(workspaceFile);
            Directory.Delete(folder);
        }
    }

    private static void CheckTriggerOverview()
    {
        var first = OrderFixture("方案宏 A");
        var second = OrderFixture("方案宏 B");
        first.Trigger = second.Trigger = new MacroTrigger
            { Kind = TriggerKind.Shortcut, Key = Keys.F8, Modifiers = Modifiers.Ctrl | Modifiers.Alt };
        string folder = Path.Combine(Path.GetTempPath(), $"InputToolbox-overview-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var library = new MacroLibrary(folder);
            Expect(library.TrySave(MacroWorkspace.Create([first, second])), "Trigger overview fixture could not save.");
            var macros = library.Load().Schemes.Single().Macros;
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
            DataGridView Grid(TriggerOverviewDialog dialog) =>
                (DataGridView)typeof(TriggerOverviewDialog).GetField("grid", instance)!.GetValue(dialog)!;
            string Warning(TriggerOverviewDialog dialog) =>
                ((Label)typeof(TriggerOverviewDialog).GetField("warning", instance)!.GetValue(dialog)!).Text;
            Color red = Theme.Danger;
            using (var overview = new TriggerOverviewDialog(macros, _ => { }))
            {
                var grid = Grid(overview);
                Expect(grid.Rows.Count == 2 && grid.Rows.Cast<DataGridViewRow>().All(row => row.DefaultCellStyle.ForeColor == red),
                    "Both enabled conflict rows must be red.");
                Expect(Warning(overview) == MacroTrigger.ValidateTriggers(macros) &&
                    Warning(overview).Contains(first.Name) && Warning(overview).Contains(second.Name),
                    "Overview did not show the shared conflict warning.");
            }
            macros[1].Enabled = false;
            Guid selected = Guid.Empty;
            using var disabled = new TriggerOverviewDialog(macros, id => selected = id);
            var disabledGrid = Grid(disabled);
            Expect(disabledGrid.Rows.Count == 2 && (string)disabledGrid.Rows[1].Cells[3].Value == "已停用" &&
                disabledGrid.Rows.Cast<DataGridViewRow>().All(row => row.DefaultCellStyle.ForeColor != red) &&
                !Warning(disabled).Contains(second.Name), "A disabled binding remained a conflict.");
            typeof(DataGridView).GetMethod("OnCellDoubleClick", instance)!.Invoke(disabledGrid, [new DataGridViewCellEventArgs(0, 1)]);
            Expect(selected == second.Id, "Double-click did not select the row's macro.");
            Console.WriteLine("Trigger overview: conflicts colored, double-click selects the macro");
        }
        finally
        {
            File.Delete(Path.Combine(folder, "macros.v2"));
            Directory.Delete(folder);
        }
    }

    private static void CheckListReorder()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"InputToolbox-list-order-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var library = new MacroLibrary(folder);
            Expect(library.TrySave(MacroWorkspace.Create([OrderFixture("List order")])), "List order fixture could not save.");
            using var page = new MacroPage(library);
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
            var pageType = typeof(MacroPage);
            ((RadioButton)pageType.GetField("listView", instance)!.GetValue(page)!).Checked = true;
            var select = pageType.GetMethod("Select", instance, null, [typeof(int)], null)!;
            ActionKind[] Order() => ExecuteSteps(page.Current).Select(step => step.Kind).ToArray();
            var original = Order();
            select.Invoke(page, [0]);
            Expect(page.HandleEditorKey(Keys.Alt | Keys.Up) && Order().SequenceEqual(original),
                "Alt+Up at the first row must be consumed without moving the step.");
            Expect(page.HandleEditorKey(Keys.Alt | Keys.Down) && Order().SequenceEqual([ActionKind.Text, ActionKind.Wait, ActionKind.Keys]),
                "Alt+Down did not move the selected step in execution order.");
            var reordered = Order();
            Expect(page.HandleEditorKey(Keys.Alt | Keys.Up) && Order().SequenceEqual(original),
                "Alt+Up did not move the selected step back.");
            Expect(page.HandleEditorKey(Keys.Control | Keys.Z) && Order().SequenceEqual(reordered),
                "List keyboard reorder could not be undone.");
            select.Invoke(page, [2]);
            Expect(page.HandleEditorKey(Keys.Alt | Keys.Down) && Order().SequenceEqual(reordered),
                "Alt+Down at the last row must be consumed without moving the step.");
            Console.WriteLine("List reorder: Alt+Up/Down moves the selected step");
        }
        finally
        {
            File.Delete(Path.Combine(folder, "macros.v2"));
            Directory.Delete(folder);
        }
    }

    private static MacroRecipe OrderFixture(string name) => new()
    {
        Name = name,
        Steps =
        [
            Delay(100),
            TextStep("A"),
            new MacroStep { Kind = ActionKind.Keys, Key = Keys.B },
        ],
    };

    private static MacroStep TextStep(string value) => new() { Kind = ActionKind.Text, Text = value };

    private static MacroRecipe SavedRecipe(MacroLibrary store, string name) =>
        store.Load().Schemes.SelectMany(scheme => scheme.Macros).First(macro => macro.Name == name);

    private static List<MacroStep> ExecuteSteps(MacroRecipe recipe)
    {
        using var lane = new MacroLane(recipe.Steps, recipe.Timing ?? new ClockSettings(), 0);
        var executed = new List<MacroStep>();
        while (!lane.Cursor.Done)
        {
            executed.Add(lane.Cursor.Current);
            lane.Cursor.Advance();
        }
        return executed;
    }

    private static void RenderParallelDialog(string output)
    {
        Application.EnableVisualStyles();
        using var dialog = new ParallelGroupDialog(null, "ms")
        {
            StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false,
        };
        dialog.AppendStep(0, new MacroStep { Kind = ActionKind.Keys, Key = Keys.W, Hold = 80 });
        dialog.AppendStep(0, Delay(120));
        dialog.AppendStep(1, new MacroStep { Kind = ActionKind.Click, X = 720, Y = 530 });
        dialog.Show();
        Application.DoEvents();
        using var bitmap = new Bitmap(dialog.Width, dialog.Height);
        dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dialog.Size));
        bitmap.Save(output, System.Drawing.Imaging.ImageFormat.Png);
        dialog.Close();
        Console.WriteLine($"Parallel dialog screenshot: {output}");
    }

    private static void RenderForm(string output, bool compact = false, bool openPalette = false, bool timeline = false,
        bool slotBoard = false, bool gShiftLayer = false, bool settings = false)
    {
        string folder = Path.Combine(Path.GetTempPath(), "KeyboardTyper-preview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var recipes = new List<MacroRecipe>
            {
                new MacroRecipe
                {
                    Name = "整理窗口并录入",
                    Trigger = slotBoard ? new MacroTrigger { Kind = TriggerKind.MouseButton, Button = TriggerButton.XButton2, Mode = TriggerMode.Press } : null,
                    Steps = [
                        new MacroStep { Kind = ActionKind.Launch, Executable = @"C:\Windows\notepad.exe" },
                        Delay(250),
                        new MacroStep { Kind = ActionKind.Click, X = 720, Y = 530 }, Delay(120),
                        new MacroStep { Kind = ActionKind.Keys, Key = Keys.A, Modifiers = Modifiers.Ctrl },
                        new MacroStep { Kind = ActionKind.Ai, Model = "local", Prompt = "Example", Variable = "answer" },
                        new MacroStep { Kind = ActionKind.Text, Variable = "answer" },
                        Delay(900), StartLoop(3),
                        new MacroStep { Kind = ActionKind.Keys, Key = Keys.Space },
                        Delay(500),
                        new MacroStep { Kind = ActionKind.Keys, Key = Keys.Enter },
                        EndLoop()
                    ],
                },
                new MacroRecipe
                {
                    Name = "常用文字",
                    Trigger = slotBoard ? new MacroTrigger { Kind = TriggerKind.MouseButton, Button = TriggerButton.XButton1, Mode = TriggerMode.Press } : null,
                    Steps = [new MacroStep { Kind = ActionKind.Text, Text = "示例" }],
                },
                new MacroRecipe
                {
                    Name = "间隔键盘输入",
                    Trigger = slotBoard ? new MacroTrigger { Kind = TriggerKind.Shortcut, Modifiers = Modifiers.Ctrl | Modifiers.Shift, Key = Keys.K } : null,
                    Steps = [Delay(700), new MacroStep { Kind = ActionKind.Keys, Key = Keys.Tab }],
                },
            };
            if (slotBoard)
            {
                recipes.Add(new MacroRecipe
                {
                    Name = "连点冲刺",
                    Trigger = new MacroTrigger { Kind = TriggerKind.MouseButton, Button = TriggerButton.G502G7, Mode = TriggerMode.Hold },
                    Steps = [new MacroStep { Kind = ActionKind.Click, Button = ClickButton.Left, Coordinate = ClickCoordinate.CurrentPosition }],
                });
                recipes.Add(new MacroRecipe
                {
                    Name = "G层快速切窗",
                    Trigger = new MacroTrigger { Kind = TriggerKind.MouseButton, Button = TriggerButton.XButton2, Mode = TriggerMode.Press, GShift = true },
                    Steps = [new MacroStep { Kind = ActionKind.Keys, Modifiers = Modifiers.Alt, Key = Keys.Tab }],
                });
                recipes.Add(new MacroRecipe
                {
                    Name = "G层一键静音",
                    Trigger = new MacroTrigger { Kind = TriggerKind.MouseButton, Button = TriggerButton.G502G8, Mode = TriggerMode.Press, GShift = true },
                    Steps = [new MacroStep { Kind = ActionKind.Keys, Key = Keys.VolumeMute }],
                });
                recipes.Add(new MacroRecipe
                {
                    Name = "G层代码格式化",
                    Trigger = new MacroTrigger { Kind = TriggerKind.Key, Key = Keys.F8, Mode = TriggerMode.Press, GShift = true },
                    Steps = [new MacroStep { Kind = ActionKind.Keys, Modifiers = Modifiers.Shift | Modifiers.Alt, Key = Keys.F }],
                });
            }
            var fixtures = MacroWorkspace.Create(recipes);
            fixtures.Schemes[0].Name = "示例方案";
            if (slotBoard)
                fixtures.Schemes[0].GShiftTrigger = new MacroTrigger { Kind = TriggerKind.MouseButton, Button = TriggerButton.G502G6 };
            var store = new MacroLibrary(folder);
            Expect(store.TrySave(fixtures), "Failed to seed the preview library.");
            Application.EnableVisualStyles();
            if (Environment.GetEnvironmentVariable("INPUTTOOLBOX_THEME") is string themeName && Enum.TryParse(themeName, true, out ThemeMode themeMode))
                Theme.Initialize(themeMode);
            using var window = new MainForm(watchDesktop: false, library: store)
            {
                ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000),
            };
            if (compact)
                window.Size = window.MinimumSize;
            if (timeline)
                window.Size = new Size(1280, 820);
            window.Show();
            Application.DoEvents();
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var editor = (MacroPage)typeof(MainForm).GetField("macros", instance)!.GetValue(window)!;
            typeof(MacroPage).GetMethod("Select", instance)!.Invoke(editor, [timeline ? 0 : 1]);
            Application.DoEvents();
            if (timeline)
            {
                var view = (RadioButton)typeof(MacroPage).GetField("timelineView", instance)!.GetValue(editor)!;
                view.Checked = true;
                Application.DoEvents();
            }
            if (slotBoard)
            {
                editor.SetTriggersArmed(true);
                var view = (RadioButton)typeof(MacroPage).GetField("slotBoardView", instance)!.GetValue(editor)!;
                view.Checked = true;
                if (gShiftLayer)
                {
                    var boardCtrl = (MacroSlotBoard)typeof(MacroPage).GetField("slotBoard", instance)!.GetValue(editor)!;
                    boardCtrl.ViewingGShift = true;
                }
                Application.DoEvents();
                Thread.Sleep(250);
                Application.DoEvents();
            }
            if (settings)
            {
                window.Controls.Find("settingsNav", true).OfType<Button>().Single().PerformClick();
                Application.DoEvents();
            }
            if (openPalette)
                CheckPaletteLayout(editor, window);
            using var bitmap = new Bitmap(window.Width, window.Height);
            window.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
            bitmap.Save(output, System.Drawing.Imaging.ImageFormat.Png);
        }
        finally
        {
            File.Delete(Path.Combine(folder, "macros.v2"));
            Directory.Delete(folder);
        }
    }

    private static void CheckPaletteLayout(MacroPage editor, Form window)
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var editorType = typeof(MacroPage);
        var palette = (FlowLayoutPanel)editorType.GetField("palette", instance)!.GetValue(editor)!;
        var paletteArea = (Control)editorType.GetField("paletteArea", instance)!.GetValue(editor)!;
        var board = (Control)editorType.GetField("board", instance)!.GetValue(editor)!;
        int closedTop = board.Top;
        editorType.GetMethod("ShowPalette", instance)!.Invoke(editor, [2]);
        Application.DoEvents();
        void ExpectCompactPalette()
        {
            Expect(paletteArea.Visible && palette.Controls.Cast<Control>().All(button => button.Visible &&
                button.Right <= palette.ClientSize.Width && button.Bottom <= palette.ClientSize.Height),
                "The action palette clipped or hid a button.");
            int lastButtonBottom = palette.Controls.Cast<Control>().Max(button => button.Bottom);
            int gap = board.PointToScreen(Point.Empty).Y - palette.PointToScreen(new Point(0, lastButtonBottom)).Y;
            Expect(gap >= 0 && gap <= 28 * window.DeviceDpi / 96,
                $"Unexpected gap between the action buttons and the board: {gap} pixels.");
        }

        ExpectCompactPalette();
        int width = window.Width;
        window.Width = width == window.MinimumSize.Width ? width + 240 : window.MinimumSize.Width;
        Application.DoEvents();
        ExpectCompactPalette();
        window.Width = width;
        Application.DoEvents();
        ExpectCompactPalette();

        var toggle = editor.Controls.Find("addAction", true).OfType<Button>().Single();
        toggle.PerformClick();
        Application.DoEvents();
        Expect(!paletteArea.Visible && board.Top == closedTop, "Closing the action palette did not restore the board position.");
        toggle.PerformClick();
        Application.DoEvents();
        ExpectCompactPalette();
    }
}
