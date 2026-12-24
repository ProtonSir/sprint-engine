namespace SprintEngine;

/// <summary>Small, safe edits to Minecraft options.txt (other lines are kept as they are).</summary>
public static class GameOptions
{
    /// <summary>Writes narrator:0 and onboardAccessibility:false so Minecraft never shows the Narrator screen.</summary>
    public static void EnsureNarratorOff(string gameDir)
    {
        string path = Path.Combine(gameDir, "options.txt");
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();

        Set(lines, "onboardAccessibility", "false");
        Set(lines, "narrator", "0");

        Directory.CreateDirectory(gameDir);
        string temp = path + ".tmp";
        File.WriteAllLines(temp, lines);
        File.Move(temp, path, true);
        Log.Info("options.txt: narrator:0 and onboardAccessibility:false are set (" + path + ")");
    }

    /// <summary>Applies first-run hardware-tuned video settings (VSync OFF, smart FPS cap, render/sim distance) without touching user edits later.</summary>
    public static void ApplyHardwareDefaults(string gameDir, HardwareProfile profile)
    {
        string path = Path.Combine(gameDir, "options.txt");
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();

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
        string temp = path + ".tmp";
        File.WriteAllLines(temp, lines);
        File.Move(temp, path, true);
        Log.Info($"options.txt: applied {profile.Tier} hardware defaults (VSync=false, maxFps={profile.TargetMaxFps}, rd={profile.RenderDistance}, sim={profile.SimulationDistance}).");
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
