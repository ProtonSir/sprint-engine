namespace PvPPractice;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        CliOptions options;
        try
        {
            options = CliOptions.Parse(args);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "PvP Practice", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        Log.Init();
        Log.Info("=== PvP Practice Launcher 2.0.0 starting. Args: " + string.Join(' ', args) + " ===");

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            Log.Error("Unhandled UI error.", e.Exception);
            MessageBox.Show(
                "Unexpected error:\n" + e.Exception.Message + "\n\nLog file:\n" + AppPaths.LogPath,
                "PvP Practice",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Error("Unhandled error.", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("Unobserved task error.", e.Exception);
            e.SetObserved();
        };

        Application.Run(new MainForm(options));
        Log.Info("Launcher exit.");
        return Environment.ExitCode;
    }
}
