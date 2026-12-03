using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace KeyboardTyper.Checks;

internal static class DesktopChecks
{
    internal const string ReportVariable = "INPUT_TOOLBOX_DESKTOP_CHECK_REPORT";

    internal static bool Run()
    {
        if (DesktopGate.TrySkip("--desktop", out _)) return true;
        string path = Path.Combine(Path.GetTempPath(), $"KeyboardTyper-check-{Guid.NewGuid():N}.txt");
        string executable = Assembly.GetExecutingAssembly().Location;
        Environment.SetEnvironmentVariable(ReportVariable, path);
        Application.EnableVisualStyles();
        using var launcher = new Form
        {
            Text = "Input Toolbox integration check", ClientSize = new Size(410, 96),
            StartPosition = FormStartPosition.CenterScreen, ShowInTaskbar = false,
        };
        launcher.Controls.Add(new Label { Text = "Testing keyboard and mouse output on the isolated receiver.",
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter });

        using var playback = new MacroRuntimeManager { Sync = launcher };
        MacroTriggers? trigger = null;
        using var deadline = new Timer { Interval = 15000 };
        string? error = null;
        int childId = 0;
        bool testedClick = false;
        bool testedTrigger = false;
        deadline.Tick += (_, _) =>
        {
            error = "Desktop check timed out.";
            launcher.Close();
        };
        playback.Finished += report =>
        {
            if (!report.EndsWith("已完成。", StringComparison.Ordinal))
            {
                error = report;
                launcher.Close();
                return;
            }
            try
            {
                string[] state = File.ReadAllLines(path);
                childId = int.Parse(state[0]);
                if (!testedClick)
                {
                    var target = WindowsInput.TargetFromWindow(WindowsInput.GetForegroundWindow());
                    if (target.Process != (uint)childId)
                        throw new InvalidOperationException("The fixture is not in the foreground.");
                    testedClick = true;
                    playback.Start(target, IntPtr.Zero, Keys.None, new MacroRecipe
                    {
                        Name = "Test click", Steps = [new MacroStep { Kind = ActionKind.Click,
                            Button = ClickButton.Left, X = int.Parse(state[1]), Y = int.Parse(state[2]) },
                            new MacroStep { Kind = ActionKind.Wait, Units = 160 }],
                    }, pinFocus: false);
                    return;
                }
                if (state.Length != 6 || state[3] != "头🔑" || state[4] != "xxx" || state[5] != "1")
                    throw new InvalidOperationException("The fixture did not receive the expected keyboard and mouse output.");
                trigger = new MacroTriggers(launcher.Handle, () => !playback.IsRunning, (_, _) =>
                {
                    testedTrigger = true;
                    launcher.Close();
                }, _ => { });
                using var child = Process.GetProcessById(childId);
                trigger.Configure([new MacroRecipe { Name = "Interval trigger fixture", Steps = [new MacroStep { Kind = ActionKind.Wait, Units = 1 }],
                    Trigger = new MacroTrigger { Kind = TriggerKind.Interval, Seconds = 1, TargetExe = child.ProcessName + ".exe" } }], enabled: true);
                return;
            }
            catch (Exception problem)
            {
                error = problem.Message;
            }
            launcher.Close();
        };
        launcher.Shown += (_, _) =>
        {
            deadline.Start();
            playback.Start(default, launcher.Handle, Keys.None, new MacroRecipe
            {
                Name = "Test launch and keyboard",
                Steps =
                [
                    new MacroStep { Kind = ActionKind.Launch, Executable = executable },
                    new MacroStep { Kind = ActionKind.Wait, Units = 180 },
                    new MacroStep { Kind = ActionKind.Text, Text = "头🔑" },
                    new MacroStep { Kind = ActionKind.Keys, Key = Keys.Tab },
                    new MacroStep { Kind = ActionKind.LoopStart, Repetitions = 3 },
                    new MacroStep { Kind = ActionKind.Text, Text = "x" },
                    new MacroStep { Kind = ActionKind.Wait, Units = 30 },
                    new MacroStep { Kind = ActionKind.LoopEnd },
                ],
            }, pinFocus: false);
        };
        try
        {
            Application.Run(launcher);
        }
        finally
        {
            Environment.SetEnvironmentVariable(ReportVariable, null);
            trigger?.Dispose();
            if (childId != 0)
            {
                try
                {
                    using var process = Process.GetProcessById(childId);
                    if (string.Equals(process.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase))
                        process.CloseMainWindow();
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
            File.Delete(path);
        }
        if (error is not null)
            throw new InvalidOperationException(error);
        if (!testedClick || !testedTrigger)
            throw new InvalidOperationException("The desktop check ended before running its scenarios.");
        Console.WriteLine("Desktop launch, typing, Tab, loops, click, and interval trigger passed.");
        return false;
    }

    internal static void Receive(string path)
    {
        Application.EnableVisualStyles();
        using var form = new Form
        {
            Text = "Input Toolbox isolated test receiver", ClientSize = new Size(360, 145),
            StartPosition = FormStartPosition.CenterScreen, TopMost = true,
        };
        var first = new NoPasteTextBox { Location = new Point(15, 12), Width = 325, TabIndex = 0 };
        var second = new NoPasteTextBox { Location = new Point(15, 48), Width = 325, TabIndex = 1 };
        var click = new Button { Location = new Point(15, 87), Size = new Size(122, 32), Text = "Count test click", TabIndex = 2 };
        using var expiry = new Timer { Interval = 20000 };
        using var process = Process.GetCurrentProcess();
        int clicks = 0;
        void Write()
        {
            var point = click.PointToScreen(new Point(click.Width / 2, click.Height / 2));
            File.WriteAllLines(path, [process.Id.ToString(), point.X.ToString(), point.Y.ToString(), first.Text,
                second.Text, clicks.ToString()]);
        }
        form.Controls.AddRange([first, second, click]);
        form.ActiveControl = first;
        expiry.Tick += (_, _) => form.Close();
        form.Shown += (_, _) => { Write(); expiry.Start(); };
        click.Click += (_, _) => { clicks++; Write(); };
        Application.Run(form);
    }

    private sealed class NoPasteTextBox : TextBox
    {
        protected override void WndProc(ref Message message)
        {
            if (message.Msg != 0x0302)
                base.WndProc(ref message);
        }
    }
}
