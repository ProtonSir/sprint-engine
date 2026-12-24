using System.Reflection;

namespace SprintEngine;

/// <summary>Extracts the embedded wwwroot files to %AppData%\PvPPractice\web before the WebView loads them.</summary>
public static class WebAssets
{
    public static void Extract()
    {
        Directory.CreateDirectory(AppPaths.WebDir);
        Assembly assembly = Assembly.GetExecutingAssembly();
        const string prefix = "wwwroot/";
        int count = 0;

        foreach (string resource in assembly.GetManifestResourceNames())
        {
            string name = resource.Replace('\\', '/');
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;

            string relative = name[prefix.Length..];
            string[] parts = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts.Any(p => p == ".." || p == "."))
                continue;

            string target = Path.Combine(AppPaths.WebDir, Path.Combine(parts));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using Stream? stream = assembly.GetManifestResourceStream(resource);
            if (stream == null)
                continue;
            using var file = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.Read);
            stream.CopyTo(file);
            count++;
        }

        Log.Info($"Web assets extracted: {count} files to {AppPaths.WebDir}");
        if (!File.Exists(Path.Combine(AppPaths.WebDir, "index.html")))
            throw new FileNotFoundException("Embedded wwwroot/index.html was not found in the launcher build.");
    }
}
