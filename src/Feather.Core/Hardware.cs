using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Feather.Core;

public enum GpuVendor { Unknown, Nvidia, Amd, Intel }

public sealed partial record Hardware(
    string Cpu, int Cores, double RamGB,
    string Gpu, GpuVendor Vendor, double VramGB, string Driver,
    int Width, int Height, bool? Hags, bool GameMode)
{
    public bool Rtx => Vendor == GpuVendor.Nvidia && Gpu.Contains("RTX", StringComparison.OrdinalIgnoreCase);

    public static Hardware Detect(int width, int height)
    {
        var (gpu, vram, driver) = FindGpu();
        return new Hardware(
            Cpu: CpuName(),
            Cores: PhysicalCores(),
            RamGB: GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (double)(1L << 30),
            Gpu: ShortName(gpu),
            Vendor: VendorOf(gpu),
            VramGB: vram,
            Driver: driver,
            Width: width,
            Height: height,
            Hags: Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", null) is int mode ? mode == 2 : null,
            // Windows treats a missing value as on.
            GameMode: Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\GameBar", "AutoGameModeEnabled", null) is not 0);
    }

    private static string CpuName()
    {
        var name = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string ?? "Unknown processor";
        return CpuNoise().Replace(name, "").Trim();
    }

    /// <summary>The graphics card with the most memory, which is the one the sim uses on laptops too.</summary>
    private static (string Name, double VramGB, string Driver) FindGpu()
    {
        var best = ("Unknown graphics card", 0.0, "");
        using var adapters = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        foreach (var id in adapters?.GetSubKeyNames() ?? [])
        {
            if (!int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out _)) continue;
            using var key = adapters!.OpenSubKey(id);
            if (key?.GetValue("DriverDesc") is not string name) continue;
            var bytes = key.GetValue("HardwareInformation.qwMemorySize") is long q ? q : 0;
            var gb = bytes / (double)(1L << 30);
            if (gb > best.Item2 || best.Item3 == "") best = (name, gb, key.GetValue("DriverVersion") as string ?? "");
        }
        return best;
    }

    public static GpuVendor VendorOf(string gpu) =>
        gpu.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || gpu.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ? GpuVendor.Nvidia
        : gpu.Contains("Radeon", StringComparison.OrdinalIgnoreCase) || gpu.Contains("AMD", StringComparison.OrdinalIgnoreCase) ? GpuVendor.Amd
        : gpu.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? GpuVendor.Intel
        : GpuVendor.Unknown;

    private static string ShortName(string gpu) => GpuNoise().Replace(gpu, "").Trim();

    private static unsafe int PhysicalCores()
    {
        const int relationProcessorCore = 0;
        var size = 0;
        GetLogicalProcessorInformationEx(relationProcessorCore, null, ref size);
        var buffer = new byte[Math.Max(size, 1)];
        fixed (byte* p = buffer)
        {
            if (!GetLogicalProcessorInformationEx(relationProcessorCore, p, ref size)) return Math.Max(1, Environment.ProcessorCount / 2);
            var cores = 0;
            for (var offset = 0; offset < size; offset += *(int*)(p + offset + 4)) cores++;
            return cores;
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetLogicalProcessorInformationEx(int relationship, byte* buffer, ref int length);

    [GeneratedRegex(@"\((R|TM)\)|\bCPU\b.*$|\b\d+-Core Processor\b|^\d+th Gen |\bIntel\b|\bAMD\b", RegexOptions.IgnoreCase)]
    private static partial Regex CpuNoise();

    [GeneratedRegex(@"\bNVIDIA\b|\bGeForce\b|\bAMD\b|\((R|TM)\)", RegexOptions.IgnoreCase)]
    private static partial Regex GpuNoise();
}
