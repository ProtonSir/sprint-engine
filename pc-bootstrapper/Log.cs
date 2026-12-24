namespace SprintEngine;

public static class Log
{
    private static readonly object Gate = new();

    public static void Init()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDir);
            var fi = new FileInfo(AppPaths.LogPath);
            if (fi.Exists && fi.Length > 2 * 1024 * 1024)
            {
                string old = AppPaths.LogPath + ".old";
                if (File.Exists(old))
                    File.Delete(old);
                File.Move(AppPaths.LogPath, old);
            }
        }
        catch
        {
            // Logging must never stop the launcher.
        }
    }

    public static void Info(string message) => Write("INFO", message);

    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message, Exception? ex = null)
    {
        Write("ERROR", ex == null ? message : message + Environment.NewLine + ex);
    }

    private static void Write(string level, string message)
    {
        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}";
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.LogsDir);
                File.AppendAllText(AppPaths.LogPath, line + Environment.NewLine);
            }
        }
        catch
        {
            // Ignore disk errors in the logger.
        }
    }
}
