using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace KeyboardTyper.Checks;

internal static class OmmErgonomicsChecks
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    internal static void Run()
    {
        CheckMacroRecorder();
        CheckShareCode();
        CheckRevertAndNoticeBanner();
        CheckButtonSpyMatching();
        CheckGShiftTriggerRouting();
        CheckLogitechHidHelpers();
        CheckSlotBoardAndGShiftNotice();
        CheckThemes();
        Console.WriteLine("OMM ergonomics checks (recorder, share code, revert, notice banner, spy match, G-Shift, HID++, slot board) passed.");
    }

    private static void CheckMacroRecorder()
    {
        // 1. Pure chord folding + real delay + mouse click + drag + wheel + Esc stop key
        var rec = new MacroRecorder(new MacroRecordOptions
        {
            RecordDelays = true,
            MinGapMs = 25,
            HoldThresholdMs = 220,
            IncludeMouse = true,
            StopKey = Keys.Escape,
        });

        // Ctrl+C chord (0..70ms)
        rec.Record(new TriggerHooks.TriggerEvent(TriggerKind.Key, true, Keys.LControlKey), null, 0);
        rec.Record(new TriggerHooks.TriggerEvent(TriggerKind.Key, true, Keys.C), null, 15);
        rec.Record(new TriggerHooks.TriggerEvent(TriggerKind.Key, false, Keys.C), null, 55);
        rec.Record(new TriggerHooks.TriggerEvent(TriggerKind.Key, false, Keys.LControlKey), null, 70);

        // Wait ~245ms, then long hold of Space (300..650ms = 350ms hold)
        rec.Record(new TriggerHooks.TriggerEvent(TriggerKind.Key, true, Keys.Space), null, 300);
        rec.Record(new TriggerHooks.TriggerEvent(TriggerKind.Key, false, Keys.Space), null, 650);

        // Mouse click at (400, 300) at 800..850ms
        rec.Record(new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, true, button: TriggerButton.Left), new Point(400, 300), 800);
        rec.Record(new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, false, button: TriggerButton.Left), new Point(402, 301), 850);

        // Mouse drag from (100, 100) to (250, 220) at 1000..1200ms
        rec.Record(new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, true, button: TriggerButton.Left), new Point(100, 100), 1000);
        rec.Record(new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, false, button: TriggerButton.Left), new Point(250, 220), 1200);

        // Wheel up at 1300ms
        rec.Record(new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, true, button: TriggerButton.WheelUp), new Point(250, 220), 1300);

        // Stop key Escape should stop without being added to steps
        rec.Record(new TriggerHooks.TriggerEvent(TriggerKind.Key, true, Keys.Escape), null, 1400);
        Expect(rec.StopRequested, "Pressing Escape should set StopRequested.");
        // Subsequent input ignored
        rec.Record(new TriggerHooks.TriggerEvent(TriggerKind.Key, true, Keys.A), null, 1500);

        var steps = rec.BuildSteps();
        Expect(steps.All(s => s.IsValid()), "All recorded steps must be valid.");
        Expect(steps[0].Kind == ActionKind.Keys && steps[0].Modifiers == Modifiers.Ctrl && steps[0].Key == Keys.C && steps[0].Hold == 0,
            $"Expected folded Ctrl+C chord, got {steps[0].Kind} {steps[0].Modifiers}+{steps[0].Key}");
        Expect(steps[1].Kind == ActionKind.Wait && steps[1].Milliseconds == 245,
            $"Expected 245ms gap before Space, got {steps[1].Kind} {steps[1].Milliseconds}");
        Expect(steps[2].Kind == ActionKind.Keys && steps[2].Key == Keys.Space && steps[2].Hold == 350,
            $"Expected Space hold 350ms, got {steps[2].Kind} {steps[2].Key} hold={steps[2].Hold}");
        Expect(steps.Any(s => s.Kind == ActionKind.Click && s.X == 400 && s.Y == 300),
            "Expected mouse click at (400, 300).");
        Expect(steps.Any(s => s.Kind == ActionKind.Drag && s.FromX == 100 && s.FromY == 100 && s.X == 250 && s.Y == 220),
            "Expected mouse drag from (100,100) to (250,220).");
        Expect(steps.Any(s => s.Kind == ActionKind.Wheel && s.Delta == 120),
            "Expected mouse wheel +120.");
        Expect(!steps.Any(s => s.Key == Keys.Escape || s.Key == Keys.A),
            "Stop key and post-stop keys must not appear in recorded steps.");

        // 2. Overlapping keys preserve KeyDown/KeyUp + fixed delay option
        var overlap = new MacroRecorder(new MacroRecordOptions { RecordDelays = false, FixedGapMs = 40 });
        overlap.Record(new TriggerHooks.TriggerEvent(TriggerKind.Key, true, Keys.W), null, 0);
        overlap.Record(new TriggerHooks.TriggerEvent(TriggerKind.Key, true, Keys.D), null, 100);
        overlap.Record(new TriggerHooks.TriggerEvent(TriggerKind.Key, false, Keys.D), null, 150);
        overlap.Record(new TriggerHooks.TriggerEvent(TriggerKind.Key, false, Keys.W), null, 250);
        var overlapSteps = overlap.BuildSteps();
        Expect(overlapSteps.Any(s => s.Kind == ActionKind.KeyDown && s.Key == Keys.W), "Overlapping W should emit KeyDown.");
        Expect(overlapSteps.Any(s => s.Kind == ActionKind.Keys && s.Key == Keys.D), "Inner clean tap D should fold to Keys.");
        Expect(overlapSteps.Any(s => s.Kind == ActionKind.KeyUp && s.Key == Keys.W), "Overlapping W should emit KeyUp.");
        Expect(overlapSteps.Where(s => s.Kind == ActionKind.Wait).All(s => s.Milliseconds == 40),
            "Fixed gap mode should emit 40ms waits.");
    }

    private static void CheckShareCode()
    {
        var original = new MacroRecipe
        {
            Name = "连招测试",
            Favorite = true,
            LockTarget = true,
            Timing = new ClockSettings { Kind = ClockKind.Frames, Rate = 60 },
            Trigger = new MacroTrigger { Kind = TriggerKind.MouseButton, Button = TriggerButton.G502G6, Mode = TriggerMode.Hold },
            Steps =
            [
                new MacroStep { Kind = ActionKind.Keys, Modifiers = Modifiers.Ctrl, Key = Keys.C },
                new MacroStep { Kind = ActionKind.Wait, Units = 3, Unit = TimeUnit.Clock },
                new MacroStep { Kind = ActionKind.Click, Button = ClickButton.Left, Coordinate = ClickCoordinate.CurrentPosition },
            ],
        };

        string code = MacroShareCode.Encode(original);
        Expect(code.StartsWith(MacroShareCode.Prefix, StringComparison.Ordinal), "Share code should start with ITB1:.");
        Expect(!code.Contains('\n') && !code.Contains(' '), "Share code should be compact single-line Base64Url.");

        var decoded = MacroShareCode.Decode(code);
        Expect(decoded.Name == original.Name && decoded.Steps.Count == 3 && decoded.Favorite && decoded.LockTarget,
            "Decoded share code did not preserve recipe metadata/steps.");
        Expect(decoded.Trigger?.Kind == TriggerKind.MouseButton && decoded.Trigger.Button == TriggerButton.G502G6 &&
            decoded.Trigger.Mode == TriggerMode.Hold, "Decoded share code did not preserve trigger.");
        Expect(decoded.Timing?.Kind == ClockKind.Frames && Math.Abs(decoded.Timing.Rate - 60) < 0.01,
            "Decoded share code did not preserve clock.");

        // Raw JSON fallback also accepted
        var fromJson = MacroShareCode.Decode(MacroCode.Write(original));
        Expect(fromJson.Name == original.Name, "Share code decoder should also accept raw MacroCode JSON.");

        bool threw = false;
        try { MacroShareCode.Decode("ITB1:!!!invalid!!!"); }
        catch (FormatException) { threw = true; }
        Expect(threw, "Corrupted share code should throw FormatException.");
    }

    private static void CheckRevertAndNoticeBanner()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"InputToolbox-omm-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var store = new MacroLibrary(dir);
            var m1 = new MacroRecipe
            {
                Name = "按键宏",
                Trigger = new MacroTrigger { Kind = TriggerKind.Key, Key = Keys.F6, Mode = TriggerMode.Press },
                Steps = [new MacroStep { Kind = ActionKind.Wait, Milliseconds = 120 }],
            };
            var m2 = new MacroRecipe
            {
                Name = "冲突宏",
                Trigger = new MacroTrigger { Kind = TriggerKind.Key, Key = Keys.F7, Mode = TriggerMode.Press },
                Steps = [new MacroStep { Kind = ActionKind.Wait, Milliseconds = 80 }],
            };
            var ws = new MacroWorkspace { ActiveScheme = Guid.NewGuid() };
            ws.Schemes = [new MacroScheme { Id = ws.ActiveScheme, Name = "默认", Macros = [m1, m2] }];
            Expect(store.TrySave(ws), "Failed to save test workspace.");

            using var page = new MacroPage(store);
            var noticeBanner = (Panel)typeof(MacroPage).GetField("noticeBanner", Instance)!.GetValue(page)!;
            var noticeAction = (Button)typeof(MacroPage).GetField("noticeAction", Instance)!.GetValue(page)!;
            var nameBox = (TextBox)typeof(MacroPage).GetField("name", Instance)!.GetValue(page)!;

            // Initially disarmed with an active non-manual trigger -> amber notice banner visible
            Expect(noticeBanner.Visible && noticeAction.Text == "立即启用",
                $"Expected disarmed-trigger banner, got visible={noticeBanner.Visible}, action='{noticeAction.Text}'.");

            // Clicking notice action arms triggers and hides banner
            page.SetTriggersArmed(true);
            Expect(!noticeBanner.Visible, "Notice banner should hide once triggers are armed and no conflicts exist.");

            // Edit name -> dirty -> RevertDraft restores saved name
            nameBox.Text = "改坏的名字";
            Expect(page.RevertDraft(), "RevertDraft should return true when dirty.");
            Expect(nameBox.Text == "按键宏", $"RevertDraft should restore saved name, got '{nameBox.Text}'.");
            Expect(!page.RevertDraft(), "RevertDraft should return false when clean.");

            // Introduce trigger conflict -> red conflict banner appears
            m2.Trigger = new MacroTrigger { Kind = TriggerKind.Key, Key = Keys.F6, Mode = TriggerMode.Press };
            Expect(store.TrySave(ws), "Failed to save conflicting workspace.");
            using var pageConflict = new MacroPage(store);
            var conflictBanner = (Panel)typeof(MacroPage).GetField("noticeBanner", Instance)!.GetValue(pageConflict)!;
            var conflictAction = (Button)typeof(MacroPage).GetField("noticeAction", Instance)!.GetValue(pageConflict)!;
            Expect(conflictBanner.Visible && conflictAction.Text == "查看冲突",
                $"Expected conflict banner, got visible={conflictBanner.Visible}, action='{conflictAction.Text}'.");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void CheckButtonSpyMatching()
    {
        var g502Macro = new MacroRecipe
        {
            Name = "G6 连点",
            Trigger = new MacroTrigger { Kind = TriggerKind.MouseButton, Button = TriggerButton.G502G6 },
            Steps = [new MacroStep { Kind = ActionKind.Wait, Milliseconds = 50 }],
        };
        var keyMacro = new MacroRecipe
        {
            Name = "Ctrl+Shift+K",
            Trigger = new MacroTrigger { Kind = TriggerKind.Shortcut, Modifiers = Modifiers.Ctrl | Modifiers.Shift, Key = Keys.K },
            Steps = [new MacroStep { Kind = ActionKind.Wait, Milliseconds = 50 }],
        };
        var manualMacro = new MacroRecipe
        {
            Name = "手动",
            Steps = [new MacroStep { Kind = ActionKind.Wait, Milliseconds = 50 }],
        };
        var list = new List<MacroRecipe> { g502Macro, keyMacro, manualMacro };

        var hit1 = TriggerOverviewDialog.FindMatchingMacros(list, new TriggerBinding(Keys.None, button: TriggerButton.G502G6));
        Expect(hit1.Count == 1 && hit1[0].Id == g502Macro.Id, "Button spy should match G502 G6 macro.");

        var hit2 = TriggerOverviewDialog.FindMatchingMacros(list, new TriggerBinding(Keys.K, Modifiers.Ctrl | Modifiers.Shift));
        Expect(hit2.Count == 1 && hit2[0].Id == keyMacro.Id, "Button spy should match Ctrl+Shift+K macro.");

        var miss = TriggerOverviewDialog.FindMatchingMacros(list, new TriggerBinding(Keys.F12));
        Expect(miss.Count == 0, "Unbound key should return empty match.");
    }

    private static void CheckGShiftTriggerRouting()
    {
        var gShiftKey = new MacroTrigger { Kind = TriggerKind.MouseButton, Button = TriggerButton.G502G6 };
        var normalMacro = new MacroRecipe
        {
            Name = "侧键常规",
            Trigger = new MacroTrigger { Kind = TriggerKind.MouseButton, Button = TriggerButton.XButton1, Mode = TriggerMode.Press, GShift = false },
            Steps = [new MacroStep { Kind = ActionKind.Wait, Milliseconds = 50 }],
        };
        var shiftMacro = new MacroRecipe
        {
            Name = "侧键 G-Shift 按住",
            Trigger = new MacroTrigger { Kind = TriggerKind.MouseButton, Button = TriggerButton.XButton1, Mode = TriggerMode.Hold, GShift = true },
            Steps = [new MacroStep { Kind = ActionKind.Wait, Milliseconds = 50 }],
        };
        var clashMacro = new MacroRecipe
        {
            Name = "抢占 G-Shift 键",
            Trigger = new MacroTrigger { Kind = TriggerKind.MouseButton, Button = TriggerButton.G502G6 },
            Steps = [new MacroStep { Kind = ActionKind.Wait, Milliseconds = 50 }],
        };

        // Same button in Normal vs G-Shift layer must NOT conflict
        Expect(MacroTrigger.ValidateTriggers([normalMacro, shiftMacro], gShiftKey) is null,
            "Normal and G-Shift bindings on the same button should not conflict.");
        // Binding a macro to the G-Shift key itself MUST report a conflict
        Expect(MacroTrigger.ValidateTriggers([normalMacro, clashMacro], gShiftKey) is string clash && clash.Contains("G-Shift"),
            "Macro using the same button as G-Shift key must trigger conflict warning.");

        // JSON scheme & share code round-trip preserves GShiftTrigger and GShift flag
        var scheme = new MacroScheme { Name = "双层方案", GShiftTrigger = gShiftKey, Macros = [normalMacro, shiftMacro] };
        var roundTripScheme = MacroCode.ReadScheme(MacroCode.Write(scheme));
        Expect(roundTripScheme.GShiftTrigger?.Kind == TriggerKind.MouseButton &&
            roundTripScheme.GShiftTrigger.Button == TriggerButton.G502G6, "Scheme GShiftTrigger lost in MacroCode round-trip.");
        Expect(roundTripScheme.Macros[1].Trigger?.GShift == true, "Macro Trigger.GShift lost in MacroCode round-trip.");
        var decodedShift = MacroShareCode.Decode(MacroShareCode.Encode(shiftMacro));
        Expect(decodedShift.Trigger?.GShift == true, "Macro Trigger.GShift lost in MacroShareCode round-trip.");

        // Runtime dual-layer dispatch & release-after-unshifting cleanup
        var started = new List<Guid>();
        var stopped = new List<Guid>();
        var activeRuns = new Dictionary<Guid, Guid>();
        using var router = new MacroTriggers(IntPtr.Zero, () => true,
            (recipe, _) =>
            {
                started.Add(recipe.Id);
                activeRuns[recipe.Id] = Guid.NewGuid();
            },
            _ => { },
            id => activeRuns.TryGetValue(id, out var rid) ? rid : null,
            (macroId, _) =>
            {
                stopped.Add(macroId);
                return activeRuns.Remove(macroId);
            },
            installHooks: false,
            foregroundImage: () => "app.exe");

        router.Configure([normalMacro, shiftMacro], enabled: true, gShiftTrigger: gShiftKey);

        // 1. Press XButton1 without G-Shift -> fires normalMacro
        router.HandleInput(new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, true, button: TriggerButton.XButton1));
        router.HandleInput(new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, false, button: TriggerButton.XButton1));
        Expect(started.Count == 1 && started[0] == normalMacro.Id, "Normal press should fire normalMacro.");

        // 2. Hold G-Shift -> press XButton1 -> fires shiftMacro
        router.HandleInput(new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, true, button: TriggerButton.G502G6));
        Expect(router.IsGShiftActive, "Holding G502G6 should activate G-Shift.");
        router.HandleInput(new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, true, button: TriggerButton.XButton1));
        Expect(started.Count == 2 && started[1] == shiftMacro.Id, "G-Shift press should fire shiftMacro.");

        // 3. Release G-Shift FIRST, then release XButton1 -> shiftMacro Hold run must STILL stop cleanly
        router.HandleInput(new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, false, button: TriggerButton.G502G6));
        Expect(!router.IsGShiftActive, "Releasing G502G6 should deactivate G-Shift.");
        router.HandleInput(new TriggerHooks.TriggerEvent(TriggerKind.MouseButton, false, button: TriggerButton.XButton1));
        Expect(stopped.Contains(shiftMacro.Id), "Releasing trigger after releasing G-Shift must still stop Hold run.");
    }

    private static void CheckLogitechHidHelpers()
    {
        Expect(LogitechHid.TryParsePid(@"\\?\hid#vid_046d&pid_c08b&mi_01&col05#7&1234", out ushort pid1) && pid1 == 0xC08B,
            "Failed to parse G502 HERO PID.");
        Expect(LogitechHid.FriendlyModelName(0xC08B) == "G502 HERO", "Friendly name mismatch for C08B.");
        Expect(LogitechHid.FriendlyModelName(0xC094) == "PRO X SUPERLIGHT", "Friendly name mismatch for C094.");
        Expect(LogitechHid.FriendlyModelName(0x9999).Contains("9999"), "Unknown PID fallback should include hex PID.");
        Expect(!LogitechHid.TryParsePid(@"\\?\hid#vid_1234", out _), "Path without PID should return false.");

        var dev = new LogitechDeviceInfo
        {
            Name = "G502 X LIGHTSPEED",
            ProductId = 0xC09A,
            DeviceIndex = 1,
            SupportsMouseButtonSpy = true,
            SupportsOnboardProfiles = true,
            ButtonCount = 11,
            OnboardMode = 1,
            BatteryPercent = 87,
        };
        Expect(dev.IsWireless && dev.SupportsDirectSpy, "Wireless G502 X with 11 buttons should support direct spy.");
        Expect(dev.Summary.Contains("G502 X LIGHTSPEED") && dev.Summary.Contains("87%") && dev.Summary.Contains("板载模式"),
            $"Unexpected device summary: {dev.Summary}");
    }

    private static void CheckSlotBoardAndGShiftNotice()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"InputToolbox-gshift-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var store = new MacroLibrary(dir);
            var gMacro = new MacroRecipe
            {
                Name = "G层连招",
                Trigger = new MacroTrigger { Kind = TriggerKind.MouseButton, Button = TriggerButton.XButton2, GShift = true },
                Steps = [new MacroStep { Kind = ActionKind.Wait, Milliseconds = 60 }],
            };
            var ws = new MacroWorkspace { ActiveScheme = Guid.NewGuid() };
            ws.Schemes = [new MacroScheme { Id = ws.ActiveScheme, Name = "默认", Macros = [gMacro] }];
            Expect(store.TrySave(ws), "Failed to save G-Shift test workspace.");

            using var page = new MacroPage(store);
            page.SetTriggersArmed(true);
            var noticeBanner = (Panel)typeof(MacroPage).GetField("noticeBanner", Instance)!.GetValue(page)!;
            var noticeAction = (Button)typeof(MacroPage).GetField("noticeAction", Instance)!.GetValue(page)!;
            Expect(noticeBanner.Visible && noticeAction.Text == "设置 G-Shift 键",
                $"Expected missing G-Shift key banner, got visible={noticeBanner.Visible}, action='{noticeAction.Text}'.");

            Expect(page.SetGShiftTrigger(new MacroTrigger { Kind = TriggerKind.MouseButton, Button = TriggerButton.G502G6 }),
                "SetGShiftTrigger should succeed for G502G6.");
            Expect(page.ActiveGShiftTrigger?.Button == TriggerButton.G502G6, "ActiveGShiftTrigger should persist.");
            Expect(!noticeBanner.Visible, "Banner should hide once G-Shift key is configured and triggers are armed.");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void CheckThemes()
    {
        foreach (var palette in new[] { Palette.Dark, Palette.Light })
        {
            var slots = palette.Slots;
            var duplicate = slots.GroupBy(slot => slot.Value.ToArgb()).FirstOrDefault(group => group.Count() > 1);
            Expect(duplicate is null, $"{palette.Name}配色中 {string.Join("/", duplicate?.Select(s => s.Slot) ?? [])} 颜色重复，切换主题时会串色。");
            Expect(palette.ActionAccents.Length == 8 && palette.TrackFills.Length == 5 && palette.TrackAccents.Length == 5,
                $"{palette.Name}配色的绘制表长度不正确。");
        }
        Expect(Palette.Dark.Slots.Count == Palette.Light.Slots.Count, "亮/暗配色槽位数量不一致。");
        var shared = Palette.Dark.Slots.Select(s => s.Value.ToArgb()).Intersect(Palette.Light.Slots.Select(s => s.Value.ToArgb())).ToList();
        Expect(shared.Count == 0, $"亮/暗配色存在相同颜色（{string.Join(",", shared.Select(v => Color.FromArgb(v)))}），来回切换时会串色。");
        Expect(new AppSettings().Appearance == ThemeMode.Dark, "默认外观应为暗色。");

        var original = Theme.Mode;
        Theme.Initialize(ThemeMode.Dark);
        try
        {
            using var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000) };
            var primary = Theme.Button("运行", primary: true);
            var danger = Theme.Button("删除", danger: true);
            var box = new TextBox();
            var panel = new Panel { BackColor = Theme.Background, Dock = DockStyle.Fill };
            panel.Controls.AddRange([primary, danger, box]);
            form.Controls.Add(panel);
            form.Show();
            Theme.ApplyTo(form);
            Expect(form.BackColor == Palette.Dark.Surface && box.BackColor == Palette.Dark.Input, "暗色下窗体或输入框未套用暗色。");

            Theme.SetMode(ThemeMode.Light);
            Expect(panel.BackColor == Palette.Light.Background, "切到亮色后面板背景未更新。");
            Expect(primary.BackColor == Palette.Light.Accent && primary.ForeColor == Palette.Light.OnAccent, "切到亮色后主按钮配色错误。");
            Expect(danger.FlatAppearance.BorderColor == Palette.Light.DangerBorder, "切到亮色后危险按钮边框未更新。");
            Expect(box.BackColor == Palette.Light.Input && box.ForeColor == Palette.Light.Text, "切到亮色后输入框未更新。");

            Theme.SetMode(ThemeMode.Dark);
            Expect(panel.BackColor == Palette.Dark.Background && primary.ForeColor == Palette.Dark.OnAccent &&
                box.BackColor == Palette.Dark.Input, "切回暗色后配色未还原。");
            form.Close();
            CheckMainFormRoundTrip();
        }
        finally
        {
            Theme.Initialize(original == ThemeMode.System ? ThemeMode.Dark : original);
        }
    }

    private static void CheckMainFormRoundTrip()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"InputToolbox-theme-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            using var window = new MainForm(watchDesktop: false, library: new MacroLibrary(dir))
            {
                ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000),
            };
            window.Show();
            Application.DoEvents();
            var light = new HashSet<int>(Palette.Light.Slots.Select(slot => slot.Value.ToArgb()));
            var dark = new HashSet<int>(Palette.Dark.Slots.Select(slot => slot.Value.ToArgb()));

            IEnumerable<string> Offenders(HashSet<int> foreign)
            {
                var found = new List<string>();
                void Visit(Control c, string path)
                {
                    string here = $"{path}/{c.GetType().Name}{(string.IsNullOrEmpty(c.Name) ? "" : "#" + c.Name)}{(c is Label or ButtonBase ? "'" + c.Text + "'" : "")}";
                    if (foreign.Contains(c.BackColor.ToArgb()) && c.BackColor.A != 0)
                        found.Add($"{here} back={c.BackColor}");
                    if (foreign.Contains(c.ForeColor.ToArgb()))
                        found.Add($"{here} fore={c.ForeColor}");
                    foreach (Control child in c.Controls)
                        Visit(child, here);
                }
                Visit(window, "");
                return found;
            }

            for (int round = 0; round < 2; round++)
            {
                Theme.SetMode(ThemeMode.Light);
                Application.DoEvents();
                var stale = Offenders(dark).ToList();
                Expect(stale.Count == 0, "切到亮色后仍有暗色残留：" + string.Join("; ", stale.Take(6)));
                Theme.SetMode(ThemeMode.Dark);
                Application.DoEvents();
                stale = Offenders(light).ToList();
                Expect(stale.Count == 0, "切回暗色后仍有亮色残留：" + string.Join("; ", stale.Take(6)));
            }
            window.Close();
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
