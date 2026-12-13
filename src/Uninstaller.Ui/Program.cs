using System.Windows.Forms;
using Uninstaller.Engine;

namespace Uninstaller.Ui;

static class Program
{
    private const string MutexName = @"Local\PortableUninstaller.Singleton";

    [STAThread]
    static int Main()
    {
        ApplicationConfiguration.Initialize();
        using var mutex = new Mutex(false, MutexName);
        bool createdNew;
        try { createdNew = mutex.WaitOne(TimeSpan.Zero); }
        catch (AbandonedMutexException) { createdNew = true; }
        if (!createdNew)
        {
            MessageBox.Show("卸载工具已在运行，请切换到已有窗口。", "已在运行", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => HandleFatal(e.Exception, "界面线程异常");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => HandleFatal(e.ExceptionObject as Exception, "未处理异常");
        Application.Run(new Form1());
        return 0;
    }

    private static void HandleFatal(Exception? exception, string context)
    {
        exception ??= new InvalidOperationException("未知异常");
        var file = CrashLog.Write(new PlanService().DataRoot, context, exception);
        try
        {
            MessageBox.Show($"程序发生错误：{exception.Message}\r\n\r\n诊断日志：{file}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch { }
    }
}
