using System.Diagnostics;

namespace SprintEngine;

/// <summary>Opens web links in the browser chosen in Settings (Chrome by default, fallback System Default).</summary>
public static class BrowserLauncher
{
    public static string DisplayName(string preferred) => preferred switch
    {
        "chrome" => "Chrome",
        "edge" => "Edge",
        "opera" => "Opera",
        _ => "System Default",
    };

    public static string? FindBrowserExe(string preferred)
    {
        var candidates = new List<string>();
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        switch (preferred)
        {
            case "chrome":
                candidates.Add(Path.Combine(pf, "Google", "Chrome", "Application", "chrome.exe"));
                candidates.Add(Path.Combine(pf86, "Google", "Chrome", "Application", "chrome.exe"));
                candidates.Add(Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe"));
                break;
            case "edge":
                candidates.Add(Path.Combine(pf86, "Microsoft", "Edge", "Application", "msedge.exe"));
                candidates.Add(Path.Combine(pf, "Microsoft", "Edge", "Application", "msedge.exe"));
                break;
            case "opera":
                candidates.Add(Path.Combine(local, "Programs", "Opera", "opera.exe"));
                candidates.Add(Path.Combine(local, "Programs", "Opera", "launcher.exe"));
                candidates.Add(Path.Combine(pf, "Opera", "launcher.exe"));
                candidates.Add(Path.Combine(pf86, "Opera", "launcher.exe"));
                break;
        }

        candidates.Add(Path.Combine(pf, "Google", "Chrome", "Application", "chrome.exe"));
        candidates.Add(Path.Combine(pf86, "Google", "Chrome", "Application", "chrome.exe"));
        candidates.Add(Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe"));
        candidates.Add(Path.Combine(pf86, "Microsoft", "Edge", "Application", "msedge.exe"));
        candidates.Add(Path.Combine(pf, "Microsoft", "Edge", "Application", "msedge.exe"));
        candidates.Add(Path.Combine(local, "Programs", "Opera", "opera.exe"));
        candidates.Add(Path.Combine(local, "Programs", "Opera", "launcher.exe"));

        return candidates.FirstOrDefault(File.Exists);
    }

    public static bool Open(string url, string preferred)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || (uri.Scheme != "https" && uri.Scheme != "http"))
            throw new InvalidOperationException("Only web links can be opened.");
        return OpenUri(url, preferred);
    }

    private static bool OpenUri(string url, string preferred)
    {
        try
        {
            if (preferred != "system")
            {
                string? exe = FindBrowserExe(preferred);
                if (exe != null)
                {
                    Process.Start(new ProcessStartInfo(exe, "\"" + url + "\"") { UseShellExecute = false });
                    Log.Info($"Opened link in {preferred}: {url}");
                    return true;
                }
                Log.Warn("Preferred browser not found (" + preferred + "). Using the system default browser.");
            }

            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            Log.Info("Opened link in the system default browser: " + url);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Could not open the browser: " + ex.Message);
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                return true;
            }
            catch (Exception ex2)
            {
                Log.Warn("Could not open the system browser: " + ex2.Message);
                return false;
            }
        }
    }
}
