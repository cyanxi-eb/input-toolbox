using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KeyboardTyper.Checks;

internal static class GestureDesktopChecks
{
    // This opt-in integration check only sends input to its own separate receiver process.
    internal static void Receive(string log)
    {
        using var form = new Form { Text = "Input Toolbox gesture check", ClientSize = new Size(520, 400),
            StartPosition = FormStartPosition.CenterScreen, KeyPreview = true };
        if (Screen.PrimaryScreen.WorkingArea.Contains(new Rectangle(350, 245, 530, 450)))
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(350, 245);
        }
        var field = new TextBox { Multiline = true, Dock = DockStyle.Fill, ImeMode = ImeMode.Disable };
        form.Controls.Add(field);
        var clock = Stopwatch.StartNew();
        void Record(string value) => File.AppendAllText(log, $"{value} {clock.ElapsedMilliseconds}{Environment.NewLine}");
        field.KeyDown += (_, e) => Record("down " + e.KeyCode);
        field.KeyUp += (_, e) => Record("up " + e.KeyCode);
        field.MouseUp += (_, e) => Record("up " + e.Button);
        field.MouseWheel += (_, e) => Record("wheel " + e.Delta);
        form.Shown += (_, _) => { form.Activate(); field.Focus(); Record("ready"); };
        using var limit = new Timer { Interval = 30000 };
        limit.Tick += (_, _) => form.Close();
        limit.Start();
        Application.Run(form);
    }

    internal static void Run()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"InputToolbox-gesture-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string log = Path.Combine(directory, "events.txt");
        using var form = new MainForm(watchDesktop: false, library: new MacroLibrary(directory));
        var playback = (Playback)typeof(MainForm).GetField("playback", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(form)!;
        string state = "", message = "";
        playback.Completed += (result, report) => { state = result; message = report; };
        Exception? failure = null;
        form.Shown += async (_, _) =>
        {
            try
            {
                await Task.Yield(); // Finish showing the launcher before its receiver can take focus.
                using var receiver = Process.Start(Assembly.GetExecutingAssembly().Location, $"--input-receiver \"{log}\"");
                try
                {
                    await Until(() => { receiver.Refresh(); return File.Exists(log) && receiver.MainWindowHandle != IntPtr.Zero; }, "receiver startup");
                    var target = WindowsInput.TargetFromWindow(receiver.MainWindowHandle);
                    await Until(() => WindowsInput.GetForegroundWindow() == target.Window ||
                        (WindowsInput.SetForegroundWindow(target.Window) && WindowsInput.GetForegroundWindow() == target.Window),
                        "foreground activation");
                    void Start(params MacroStep[] steps)
                    {
                        if (WindowsInput.GetForegroundWindow() != target.Window)
                            throw new InvalidOperationException("Receiver lost foreground.");
                        state = "";
                        string? error = playback.Start(target, IntPtr.Zero, Keys.None, new MacroRecipe
                            { Name = "fixture", Steps = steps.ToList(), LockTarget = true }, pinFocus: false);
                        if (error != null) throw new InvalidOperationException(error);
                    }
                    async Task Complete()
                    {
                        await Until(() => !playback.IsRunning, "playback completion");
                        if (state != "succeeded") throw new InvalidOperationException(message);
                        await Task.Delay(60);
                    }
                    long[] Times(string prefix) => File.ReadAllLines(log).Where(line => line.StartsWith(prefix + " "))
                        .Select(line => long.Parse(line.Split(' ').Last())).ToArray();
                    var key = new MacroStep { Kind = ActionKind.Keys, Key = Keys.W, Hold = 1200 };
                    var click = new MacroStep { Kind = ActionKind.Click, Coordinate = ClickCoordinate.TargetWindow,
                        X = 100, Y = 100, Repeat = 5, Interval = 200 };
                    var wheel = new MacroStep { Kind = ActionKind.Wheel, Coordinate = ClickCoordinate.TargetWindow,
                        X = 100, Y = 100, Delta = -360 };
                    Start(key, click, wheel);
                    await Complete();
                    long hold = Times("up W").Single() - Times("down W").First();
                    long[] clicks = Times("up Left");
                    if (hold < 1150 || hold > 1450 || clicks.Length != 5 ||
                        clicks.Zip(clicks.Skip(1), (a, b) => b - a).Any(gap => gap < 175 || gap > 300) ||
                        Times("wheel -360").Length != 1)
                        throw new InvalidOperationException("Incorrect hold duration, repeat cadence or wheel delta.");
                    Console.WriteLine($"Receiver: W held {hold} ms, click timestamps [{string.Join(", ", clicks)}] ms, wheel -360.");

                    var drag = new MacroStep { Kind = ActionKind.Drag, Coordinate = ClickCoordinate.TargetWindow,
                        FromX = 60, FromY = 80, X = 420, Y = 300, Milliseconds = 650 };
                    if (!WindowsInput.TryGetWindowBounds(target.Window, out var bounds))
                        throw new InvalidOperationException("Receiver bounds unavailable.");
                    if (bounds.Contains(400, 300) && bounds.Contains(800, 600))
                    {
                        drag.FromX = 400 - bounds.Left;
                        drag.FromY = 300 - bounds.Top;
                        drag.X = 800 - bounds.Left;
                        drag.Y = 600 - bounds.Top;
                    }
                    Start(drag);
                    await Complete();
                    if (Math.Abs(Cursor.Position.X - bounds.Left - drag.X) > 1 ||
                        Math.Abs(Cursor.Position.Y - bounds.Top - drag.Y) > 1)
                        throw new InvalidOperationException("Drag did not reach its endpoint.");
                    Start(drag);
                    await Until(() => WindowsInput.IsDown(Keys.LButton) && Cursor.Position.X > bounds.Left + drag.FromX + 5, "drag progress");
                    playback.Cancel();
                    await Until(() => !WindowsInput.IsDown(Keys.LButton), "button release");
                    if (state != "cancelled") throw new InvalidOperationException("Drag was not cancelled.");
                    Console.WriteLine("Drag reached its endpoint; cancelling the next drag released the left button.");

                    Start(new MacroStep { Kind = ActionKind.KeyDown, Key = Keys.W, Modifiers = Modifiers.Shift },
                        new MacroStep { Kind = ActionKind.Wait, Milliseconds = 3000 });
                    await Until(() => WindowsInput.IsDown(Keys.W) && WindowsInput.IsDown(Keys.LShiftKey), "held chord");
                    form.Close();
                    if (WindowsInput.IsDown(Keys.W) || WindowsInput.IsDown(Keys.LShiftKey))
                        throw new InvalidOperationException("Keys remained down after closing the workbench.");
                    Console.WriteLine("Closing the real main window released W and Shift.");
                }
                finally { receiver.CloseMainWindow(); receiver.WaitForExit(2000); }
            }
            catch (Exception e) { failure = e; }
            finally { if (!form.IsDisposed) form.Close(); }
        };
        try { Application.Run(form); }
        finally { Directory.Delete(directory, recursive: true); }
        if (failure != null) throw new InvalidOperationException("Desktop gesture checks failed.", failure);
    }

    private static async Task Until(Func<bool> ready, string condition)
    {
        var elapsed = Stopwatch.StartNew();
        while (!ready())
        {
            if (elapsed.ElapsedMilliseconds > 6000)
                throw new TimeoutException($"Timed out waiting for {condition}.");
            await Task.Delay(15);
        }
    }
}
