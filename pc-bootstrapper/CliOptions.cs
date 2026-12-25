namespace SprintEngine;

public sealed class CliOptions
{
    public const string ManifestUrl = "https://github.com/ProtonSir/sprint-engine/releases/download/launcher-pack/launcher-manifest.json";

    /// <summary>Local .mrpack path for testing before Cloudflare is set up.</summary>
    public string? TestMrpack { get; private set; }

    /// <summary>Re-apply the pack even when the installed version matches.</summary>
    public bool ForceSync { get; private set; }

    /// <summary>Re-run the Minecraft, Fabric and Java install even when it is already installed.</summary>
    public bool Repair { get; private set; }

    /// <summary>Test helper: use this program as the "game" process (for example ping.exe -t 127.0.0.1).</summary>
    public string? TestGame { get; private set; }

    /// <summary>Runs scripted UI checks and writes logs\selftest-phase1.txt.</summary>
    public bool SelfTest { get; private set; }

    /// <summary>Second launch: checks that the installed pack version skips downloads.</summary>
    public bool SelfTestPhase2 { get; private set; }

    /// <summary>Safe, non-destructive checks: backup, live Modrinth (3 categories), IGN match rejection, Looks tab.</summary>
    public bool SelfTestTasks { get; private set; }

    /// <summary>Updates the launcher without a window and starts the new version. Does nothing when this is the newest.</summary>
    public bool UpdateNow { get; private set; }

    /// <summary>The new version was just installed over the old one (true), or that did not work (false).</summary>
    public bool? UpdateResult { get; private set; }

    public string[] RawArgs { get; private set; } = Array.Empty<string>();

    public static CliOptions Parse(string[] args)
    {
        var o = new CliOptions { RawArgs = args };
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a.Equals("--force-sync", StringComparison.OrdinalIgnoreCase))
            {
                o.ForceSync = true;
            }
            else if (a.Equals("--repair", StringComparison.OrdinalIgnoreCase))
            {
                o.Repair = true;
            }
            else if (a.Equals("--update-now", StringComparison.OrdinalIgnoreCase))
            {
                o.UpdateNow = true;
            }
            else if (a.Equals("--updated", StringComparison.OrdinalIgnoreCase))
            {
                o.UpdateResult = true;
            }
            else if (a.Equals("--update-failed", StringComparison.OrdinalIgnoreCase))
            {
                o.UpdateResult = false;
            }
            else if (a.Equals("--self-test", StringComparison.OrdinalIgnoreCase))
            {
                o.SelfTest = true;
            }
            else if (a.Equals("--self-test-phase2", StringComparison.OrdinalIgnoreCase))
            {
                o.SelfTestPhase2 = true;
            }
            else if (a.Equals("--self-test-tasks", StringComparison.OrdinalIgnoreCase))
            {
                o.SelfTestTasks = true;
            }
            else if (a.Equals("--test-mrpack", StringComparison.OrdinalIgnoreCase))
            {
                o.TestMrpack = Path.GetFullPath(RequireValue(args, ref i, a));
            }
            else if (a.Equals("--test-game", StringComparison.OrdinalIgnoreCase))
            {
                o.TestGame = RequireValue(args, ref i, a);
            }
        }
        return o;
    }

    private static string RequireValue(string[] args, ref int i, string flag)
    {
        if (i + 1 >= args.Length)
            throw new ArgumentException(flag + " needs a value.");
        string value = args[++i].Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException(flag + " needs a value.");
        return value;
    }
}
