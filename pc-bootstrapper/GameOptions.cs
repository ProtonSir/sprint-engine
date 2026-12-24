namespace SprintEngine;

/// <summary>Small, safe edits to Minecraft options.txt (other lines are kept as they are).</summary>
public static class GameOptions
{
    /// <summary>Writes narrator:0 and onboardAccessibility:false so Minecraft never shows the Narrator screen.</summary>
    public static void EnsureNarratorOff(string gameDir)
    {
        string path = Path.Combine(gameDir, "options.txt");
        List<string> lines = Read(gameDir);

        Set(lines, "onboardAccessibility", "false");
        Set(lines, "narrator", "0");

        Directory.CreateDirectory(gameDir);
        SafeFile.WriteLines(path, lines);
        Log.Info("options.txt: narrator:0 and onboardAccessibility:false are set (" + path + ")");
    }

    /// <summary>Applies first-run hardware-tuned video settings (VSync OFF, smart FPS cap, render/sim distance) without touching user edits later.</summary>
    public static void ApplyHardwareDefaults(string gameDir, HardwareProfile profile)
    {
        string path = Path.Combine(gameDir, "options.txt");
        List<string> lines = Read(gameDir);

        Set(lines, "onboardAccessibility", "false");
        Set(lines, "narrator", "0");
        Set(lines, "enableVsync", "false");
        Set(lines, "maxFps", profile.TargetMaxFps.ToString());
        Set(lines, "renderDistance", profile.RenderDistance.ToString());
        Set(lines, "simulationDistance", profile.SimulationDistance.ToString());
        if (profile.Tier == "low")
        {
            Set(lines, "particles", "1"); // Decreased
            Set(lines, "entityShadows", "false");
        }

        Directory.CreateDirectory(gameDir);
        SafeFile.WriteLines(path, lines);
        Log.Info($"options.txt: applied {profile.Tier} hardware defaults (VSync=false, maxFps={profile.TargetMaxFps}, rd={profile.RenderDistance}, sim={profile.SimulationDistance}).");
    }

    /// <summary>Minecraft remembers fullscreen in options.txt, so the launcher's switch has to be written there too.</summary>
    public static void SetFullscreen(string gameDir, bool on)
    {
        List<string> lines = Read(gameDir);
        Set(lines, "fullscreen", on ? "true" : "false");
        SafeFile.WriteLines(Path.Combine(gameDir, "options.txt"), lines);
    }

    /// <summary>The player's options.txt, or on a new install the ones that come with the pack.</summary>
    private static List<string> Read(string gameDir)
    {
        string path = Path.Combine(gameDir, "options.txt");
        if (!File.Exists(path))
            path = Path.Combine(gameDir, "config", "practicebots", "default-options.txt");
        return File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
    }

    private static void Set(List<string> lines, string key, string value)
    {
        string prefix = key + ":";
        int index = lines.FindIndex(l => l.StartsWith(prefix, StringComparison.Ordinal));
        if (index >= 0)
            lines[index] = prefix + value;
        else
            lines.Add(prefix + value);
    }
}
