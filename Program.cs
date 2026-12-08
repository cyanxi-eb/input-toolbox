using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KeyboardTyper;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        using var instance = new Mutex(true, @"Local\KeyboardTyper.9490CF00", out bool isFirstInstance);
        if (!isFirstInstance)
        {
            MessageBox.Show("程序已经运行，请从任务栏打开。", "模拟键盘输入", MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        Theme.Initialize(AppSettings.Current.Appearance);
        using var form = new MainForm();
        _ = Task.Run(RunLog.Cleanup);
        Application.Run(form);
    }
}
