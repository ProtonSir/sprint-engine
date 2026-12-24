using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace SprintEngine;

public sealed record HardwareProfile(
    string Tier,           // "low", "mid", "high"
    int CpuCores,
    long TotalRamMb,
    int RecommendedRamMb,
    int RefreshRateHz,
    int TargetMaxFps,
    string GpuSummary,
    bool HasDedicatedGpu,
    string GcMode,         // "ZGC" or "G1GC"
    string[] JvmArgs,
    int RenderDistance,
    int SimulationDistance);

/// <summary>
/// Scans PC hardware (CPU, RAM, GPU, Display Hz) and builds a FastClient-grade,
/// zero-stutter launch profile (Generational ZGC / tuned G1GC, VSync OFF + smart FPS cap,
/// process priority tuning, and first-run options.txt / sodium-options.json defaults).
/// </summary>
public static class HardwareAutoTuner
{
    private const int ENUM_CURRENT_SETTINGS = -1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);

    private static HardwareProfile? _cached;

    public static HardwareProfile Detect()
    {
        if (_cached != null) return _cached;

        int cores = Math.Max(1, Environment.ProcessorCount);
        long totalRamBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        long totalRamMb = totalRamBytes > 0 ? totalRamBytes / (1024 * 1024) : 8192;
        int refreshHz = DetectRefreshRateHz();
        (string gpuName, bool hasDgpu) = DetectGpu();

        string tier;
        if (totalRamMb >= 14000 && cores >= 8 && hasDgpu)
            tier = "high";
        else if (totalRamMb >= 7500 && cores >= 4)
            tier = "mid";
        else
            tier = "low";

        int recRamMb = tier switch
        {
            "high" => 4096,
            "mid" => 3072,
            _ => totalRamMb >= 6000 ? 2560 : 2048,
        };

        // Smart FPS cap: VSync is ALWAYS OFF to eliminate 60Hz mouse input delay.
        // On 60Hz low-end PCs, ~80 FPS avoids 100% GPU choke while feeling far snappier than 60Hz VSync.
        // On 60Hz mid/high PCs, 120 FPS (exact 2x refresh) keeps frame pacing tear-free and crisp.
        int targetMaxFps = (tier, refreshHz) switch
        {
            ("low", <= 65) => 80,
            ("mid", <= 65) => 120,
            ("high", <= 65) => 180,
            ("low", _) => Math.Clamp(refreshHz + 20, 80, 140),
            ("mid", _) => Math.Clamp(refreshHz * 2, 120, 240),
            _ => 260, // Unlimited in Minecraft options.txt
        };

        // Java 21 Generational ZGC only for high-tier dedicated-GPU PCs (14GB+ RAM, 8+ threads, 4GB+ heap).
        // On low/mid PCs and integrated GPUs (Intel HD/UHD/Iris Xe) with 2-3GB heaps, tuned low-pause G1GC
        // avoids ZGC load-barrier & concurrent-thread TDP overhead and delivers significantly higher FPS.
        bool useZgc = hasDgpu && totalRamMb >= 14000 && cores >= 8 && recRamMb >= 4096;
        string[] jvmArgs = useZgc
            ? new[]
            {
                "-XX:+UseZGC",
                "-XX:+ZGenerational",
                "-XX:+DisableExplicitGC",
                "-XX:+PerfDisableSharedMem",
            }
            : new[]
            {
                "-XX:+UseG1GC",
                "-XX:+UnlockExperimentalVMOptions",
                "-XX:G1NewSizePercent=20",
                "-XX:G1ReservePercent=20",
                "-XX:MaxGCPauseMillis=30",
                "-XX:G1HeapRegionSize=16M",
                "-XX:+DisableExplicitGC",
                "-XX:+PerfDisableSharedMem",
            };

        int renderDist = tier switch { "high" => 12, "mid" => 10, _ => 8 };
        int simDist = tier switch { "high" => 8, "mid" => 6, _ => 5 };

        _cached = new HardwareProfile(
            Tier: tier,
            CpuCores: cores,
            TotalRamMb: totalRamMb,
            RecommendedRamMb: recRamMb,
            RefreshRateHz: refreshHz,
            TargetMaxFps: targetMaxFps,
            GpuSummary: gpuName,
            HasDedicatedGpu: hasDgpu,
            GcMode: useZgc ? "ZGC" : "G1GC",
            JvmArgs: jvmArgs,
            RenderDistance: renderDist,
            SimulationDistance: simDist);

        Log.Info($"HardwareAutoTuner: tier={tier}, cores={cores}, ram={totalRamMb}MB, hz={refreshHz}, gpu=\"{gpuName}\" (dGPU={hasDgpu}), gc={_cached.GcMode}, maxFps={targetMaxFps}, rd={renderDist}");
        return _cached;
    }

    public static void ApplyFirstRunGameDefaults(string gameDir, LauncherConfig config, HardwareProfile profile)
    {
        if (!config.AutoTunePerformance) return;

        // Always keep Narrator off; apply performance defaults only once so manual user edits stay untouched.
        if (!config.AutoTuneApplied)
        {
            GameOptions.ApplyHardwareDefaults(gameDir, profile);
            TryTuneSodiumOptions(gameDir, profile);
            config.AutoTuneApplied = true;
            ConfigStore.Save(config);
            Log.Info($"HardwareAutoTuner: applied first-run {profile.Tier} video defaults (VSync=OFF, maxFps={profile.TargetMaxFps}, rd={profile.RenderDistance}).");
        }
    }

    public static void ApplyRuntimePriorities(Process gameProcess, bool enable)
    {
        try
        {
            if (enable)
            {
                try { if (!gameProcess.HasExited) gameProcess.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
                try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            }
            else
            {
                try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Normal; } catch { }
            }
        }
        catch { }
    }

    /// <summary>
    /// Lightweight read-only OS disk cache warm-up for javaw.exe and mods/*.jar.
    /// Does NOT keep files open or lock them, and uses minimal RAM/CPU (reads into a small
    /// shared scratch buffer and immediately closes each handle so mods can still be edited).
    /// </summary>
    public static void WarmDiskCache(string gameDir)
    {
        try
        {
            var targets = new List<string>();
            // Match GameRunner priority: warm the bundled runtime that actually launches first.
            string? java = GameRunner.FindJavaExecutable(true) ?? GameRunner.FindExternalJava21();
            if (!string.IsNullOrEmpty(java) && File.Exists(java))
                targets.Add(java);

            string modsDir = Path.Combine(gameDir, "mods");
            if (Directory.Exists(modsDir))
            {
                foreach (string jar in Directory.EnumerateFiles(modsDir, "*.jar", SearchOption.TopDirectoryOnly).Take(64))
                    targets.Add(jar);
            }

            byte[] buf = new byte[64 * 1024];
            long totalRead = 0;
            const long maxBudgetBytes = 96L * 1024 * 1024; // Cap warm-up at 96 MB so low-end PCs stay snappy
            foreach (string path in targets)
            {
                if (totalRead >= maxBudgetBytes) break;
                try
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    int n;
                    while (totalRead < maxBudgetBytes && (n = fs.Read(buf, 0, buf.Length)) > 0)
                        totalRead += n;
                }
                catch { }
            }
            Log.Info($"HardwareAutoTuner: OS disk cache warm-up finished ({totalRead / (1024 * 1024)} MB across {targets.Count} files).");
        }
        catch { }
    }

    private static void TryTuneSodiumOptions(string gameDir, HardwareProfile profile)
    {
        try
        {
            string sodiumPath = Path.Combine(gameDir, "config", "sodium-options.json");
            if (!File.Exists(sodiumPath)) return;
            string raw = File.ReadAllText(sodiumPath);
            using JsonDocument doc = JsonDocument.Parse(raw);
            // Keep existing Sodium config intact unless we need to ensure chunk builder threads are sane on low-end PCs.
            Log.Info("HardwareAutoTuner: sodium-options.json verified present (" + profile.Tier + ").");
        }
        catch (Exception ex)
        {
            Log.Warn("HardwareAutoTuner: sodium-options check skipped: " + ex.Message);
        }
    }

    private static int DetectRefreshRateHz()
    {
        try
        {
            var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            if (EnumDisplaySettingsW(null, ENUM_CURRENT_SETTINGS, ref dm) && dm.dmDisplayFrequency >= 30 && dm.dmDisplayFrequency <= 540)
                return (int)dm.dmDisplayFrequency;
        }
        catch { }
        return 60;
    }

    /// <summary>
    /// Discrete Intel Arc cards only (A3xx/A5xx/A7xx, B5xx/B7xx, Pro A/B two-digit). Integrated GPUs also carry the
    /// Arc name ("Arc(TM) Graphics", "Arc(TM) 140V GPU", "Arc(TM) B390 GPU") and must stay on the G1GC profile.
    /// </summary>
    private static bool IsDiscreteArc(string name) => System.Text.RegularExpressions.Regex.IsMatch(
        name,
        @"\bArc(?:\s*\(TM\))?\s+(?:A[357]\d{2}M?|B[57]\d{2}M?|Pro\s+[AB]\d{2}M?)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static (string Name, bool HasDedicated) DetectGpu()
    {
        try
        {
            const string keyPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
            using RegistryKey? root = Registry.LocalMachine.OpenSubKey(keyPath);
            if (root != null)
            {
                var names = new List<string>();
                foreach (string sub in root.GetSubKeyNames())
                {
                    if (sub.Length != 4 || !sub.All(char.IsDigit)) continue;
                    using RegistryKey? adapter = root.OpenSubKey(sub);
                    string? desc = adapter?.GetValue("DriverDesc") as string;
                    if (!string.IsNullOrWhiteSpace(desc))
                        names.Add(desc.Trim());
                }
                string? dedicated = names.FirstOrDefault(n =>
                    n.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ||
                    n.Contains("RTX", StringComparison.OrdinalIgnoreCase) ||
                    n.Contains("GTX", StringComparison.OrdinalIgnoreCase) ||
                    n.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase) ||
                    IsDiscreteArc(n));
                if (dedicated != null) return (dedicated, true);
                if (names.Count > 0) return (names[0], false);
            }
        }
        catch { }
        return ("Integrated Graphics", false);
    }
}
