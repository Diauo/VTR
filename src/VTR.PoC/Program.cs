using VTR.UI;

namespace VTR;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Crash(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Crash(e.ExceptionObject as Exception);

        Application.Run(new MainForm());
    }
}
