using SumoLogicChat.Services;
using SumoLogicChat.UI;

namespace SumoLogicChat;

static class Program
{
    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    static void Main()
    {
        // To customize application configuration such as set high DPI settings or default font,
        // see https://aka.ms/applicationconfiguration.
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Report("UI thread", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Report("Unhandled", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { ErrorLog.Write("Unobserved task", e.Exception); e.SetObserved(); };

        try
        {
            Application.Run(new MainForm());
        }
        catch (Exception ex)
        {
            Report("Startup", ex);
        }
    }

    private static void Report(string where, Exception? ex)
    {
        if (ex == null) return;
        ErrorLog.Write(where, ex);
        MessageBox.Show($"{ex.Message}\n\n{ex.StackTrace}\n\n(Also saved to %APPDATA%\\SumoLogicChat\\error.log)",
            "Unexpected error - " + where, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}