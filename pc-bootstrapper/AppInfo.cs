using System.Reflection;

namespace SprintEngine;

/// <summary>
/// The launcher's name and version. "PvP Practice" elsewhere in the code means the modpack and its website.
/// The data folders and the pages' host names keep the launcher's first name, so nobody loses accounts or settings.
/// </summary>
public static class AppInfo
{
    public const string Name = "Sprint Engine";

    /// <summary>The version from SprintEngine.csproj, for example 2.0.2.</summary>
    public static readonly string Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    public static readonly string UserAgent = "SprintEngine/" + Version + " (github.com/ProtonSir/sprint-engine)";
}
