using System.Diagnostics;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;
using SmartResourceDispatcher.Core;

namespace CoreShift.Desktop;

public partial class MainWindow
{
    private static string ReadAssistantSnapshot(bool readGpuSensors, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string windows = ReadWmiValues("SELECT Caption FROM Win32_OperatingSystem", item => WmiText(item, "Caption")) ?? "Windows";
        var lines = new List<string> { $"Windows: {windows}, build {Environment.OSVersion.Version.Build}, {RuntimeInformation.OSArchitecture}" };

        var processors = ReadProcessors();
        uint? baseClock = processors.Count == 1 ? ReadCpuBaseFrequency() : null;
        AddSection("CPU", processors.Select(cpu => JoinDetails(cpu.Name,
            cpu.Cores is { } cores ? $"{cores} cores" : null,
            cpu.Threads is { } threads ? $"{threads} threads" : null,
            cpu.Socket is { } socket ? $"socket {socket}" : null,
            baseClock is { } clock ? $"base clock (CPUID) {clock} MHz" : null,
            cpu.FirmwareMHz is { } firmwareClock ? $"max clock (WMI) {firmwareClock} MHz" : null,
            cpu.L2KB is { } l2 ? $"L2 {FormatBytes((ulong)l2 * 1024)}" : null,
            cpu.L3KB is { } l3 ? $"L3 {FormatBytes((ulong)l3 * 1024)}" : null)));

        token.ThrowIfCancellationRequested();
        var boards = ReadMotherboards();
        var bios = ReadBiosInfo();
        AddSection("Motherboard", boards.Select(board => JoinDetails(board.Manufacturer, board.Model,
            board.Revision is { } version and not "x.x" ? $"revision {version}" : null)));
        lines.Add($"BIOS/UEFI: {JoinDetails(bios.Version, bios.Date) ?? "unavailable"}");

        var modules = ReadMemoryModules();
        var memory = TryRead(MemoryAndPagefileManager.ReadMemorySnapshot);
        ulong? installed = InstalledMemory(modules);
        lines.Add($"RAM installed: {FormatBytes(installed)}");
        lines.Add($"RAM usable by Windows: {FormatBytes(memory?.Physical.TotalBytes)}");
        lines.Add($"RAM available now: {FormatBytes(memory?.Physical.AvailableBytes)}");
        lines.Add($"Commit headroom: {FormatBytes(memory?.Commit.AvailableBytes)}");
        AddSection("RAM modules", modules.Select(module => JoinDetails($"{module.Slot}: {module.Description}",
            module.ConfiguredMillivolts is { } millivolts ? FormattableString.Invariant($"configured voltage {millivolts / 1000d:0.###} V") : null)));

        token.ThrowIfCancellationRequested();
        AddSection("GPU adapters", ReadGraphicsInfo().Select(gpu => JoinDetails(gpu.Name,
            gpu.Chip is { } chip ? $"chip reported by driver: {chip}" : null,
            gpu.PciId,
            gpu.VideoMemory is { } vram ? $"dedicated VRAM: {FormatBytes(vram)}" : null,
            gpu.Driver is { } driver ? $"driver: {driver}" : null)));

        var timings = new List<string>();
        var gpuReadings = new List<string>();
        var powerSupplies = new List<string>();
        ReadAssistantHardwareSensors(readGpuSensors, timings, gpuReadings, powerSupplies, token);
        AddSection("RAM timings (SPD minimum delays, in ns)", timings);
        AddSection("GPU readings at capture", gpuReadings, readGpuSensors ? "unavailable" : "disabled in settings");
        AddSection("Power supply device readings", powerSupplies);
        AddSection("Power supply firmware data (SMBIOS)", ReadFirmwarePowerSupplies().Select(supply => JoinDetails(
            supply.Model,
            supply.InputMillivolts is { } volts ? FormattableString.Invariant($"nominal input voltage: {volts / 1000d:0.###} V") : null)));

        token.ThrowIfCancellationRequested();
        var drive = TryRead(ReadSystemDrive);
        if (drive is not null)
            lines.Add($"Windows volume: {drive.Name}, free: {FormatBytes(drive.FreeBytes)}");
        AddSection("Physical drives", ReadBoardDrives().Select(disk => JoinDetails(disk.Name, disk.Capacity, NonEmpty(disk.Volumes))));
        return string.Join('\n', lines);

        void AddSection(string title, IEnumerable<string?> entries, string unavailable = "unavailable")
        {
            var details = entries.OfType<string>().ToArray();
            if (details.Length == 0)
            {
                lines.Add($"{title}: {unavailable}");
                return;
            }
            lines.Add(title + ":");
            lines.AddRange(details.Select(detail => "- " + detail));
        }

        static T? TryRead<T>(Func<T?> read) where T : class
        {
            try { return read(); }
            catch (Exception ex) when (IsSystemError(ex))
            {
                Debug.WriteLine(ex);
                return null;
            }
        }
    }

    private static void ReadAssistantHardwareSensors(bool readGpuSensors, List<string> timings,
        List<string> gpuReadings, List<string> powerSupplies, CancellationToken token)
    {
        var computer = new Computer
        {
            IsCpuEnabled = readGpuSensors, // Required for Intel GPU detection.
            IsGpuEnabled = readGpuSensors,
            IsMemoryEnabled = true,
            IsPsuEnabled = true
        };
        ReadHardwareMonitor(computer, () =>
        {
            foreach (var hardware in computer.Hardware)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    switch (hardware.HardwareType)
                    {
                        case HardwareType.Memory when FormatSpdTimings(hardware.Sensors) is { } spd:
                            timings.Add($"{hardware.Name}: {spd}");
                            break;
                        case HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel:
                            hardware.Update();
                            var readings = Readings(hardware, SensorType.Clock, "MHz")
                                .Concat(Readings(hardware, SensorType.Temperature, "°C")).ToArray();
                            gpuReadings.Add($"{hardware.Name}: {(readings.Length > 0 ? JoinDetails(readings) : "unavailable")}");
                            break;
                        case HardwareType.Psu:
                            hardware.Update();
                            string? voltage = JoinDetails(Readings(hardware, SensorType.Voltage, "V").ToArray());
                            powerSupplies.Add($"{hardware.Name}: {voltage ?? "voltage unavailable"}");
                            break;
                    }
                }
                catch (Exception ex) when (IsSensorError(ex)) { Debug.WriteLine(ex); }
            }
        });

        static IEnumerable<string> Readings(IHardware hardware, SensorType type, string unit) => hardware.Sensors
            .Where(sensor => sensor.SensorType == type && sensor.Value is float value && float.IsFinite(value) && value != 0)
            .Select(sensor => FormattableString.Invariant($"{sensor.Name}: {sensor.Value:0.###} {unit}"));
    }
}
