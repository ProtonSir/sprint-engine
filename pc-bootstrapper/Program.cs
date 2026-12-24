namespace SprintEngine;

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
            MessageBox.Show(ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        Log.Init();
        Log.Info("=== " + AppInfo.Name + " " + AppInfo.Version + " starting. Args: " + string.Join(' ', args) + " ===");

        LauncherUpdater.OnStart();
        if (options.UpdateNow)
            return LauncherUpdater.RunWithoutWindowAsync().GetAwaiter().GetResult();

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            Log.Error("Unhandled UI error.", e.Exception);
            MessageBox.Show(
                "Unexpected error:\n" + e.Exception.Message + "\n\nLog file:\n" + AppPaths.LogPath,
                AppInfo.Name,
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

        // The scripted UI tests drive the main window directly, so they run without the splash.
        bool testing = options.SelfTest || options.SelfTestPhase2 || options.SelfTestTasks;
        SplashHandle? splash = testing ? null : SplashForm.Start();
        Application.Run(new MainForm(options, splash));
        Log.Info("Launcher exit.");
        return Environment.ExitCode;
    }
}
