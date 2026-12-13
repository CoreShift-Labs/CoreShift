using System.Windows;
using SmartResourceDispatcher.Core;

namespace CoreShift.Desktop;

public partial class MainWindow
{
    private AssistantWindow? assistantWindow;

    private void OpenAssistant()
    {
        if (assistantWindow is { } existing)
        {
            existing.Activate();
            return;
        }
        var window = new AssistantWindow(AssistantSnapshot, ReadAssistantGpuTemperatureAsync, ReadAssistantMemoryAsync) { Owner = this };
        assistantWindow = window;
        window.Closed += (_, _) => assistantWindow = null;
        window.Show();
    }

    private async Task<float?> ReadAssistantGpuTemperatureAsync()
    {
        if (!preferences.ShowHardwareSensors)
            return null;

        string? name = dashboardGraphics?.Name ?? await RunInBackground(() =>
            ReadGraphicsInfo().OrderByDescending(adapter => adapter.VideoMemory).FirstOrDefault()?.Name, updateWeb: false);
        return name is null ? null : await RunInBackground(() => ReadDashboardGpu(name).Temperature, updateWeb: false);
    }

    private Task<MemoryKnowledge.Configuration> ReadAssistantMemoryAsync()
    {
        string? processor = componentInventory?.Cpu;
        return RunInBackground(() =>
        {
            var boards = ReadMotherboards();
            var board = boards.Count == 1 ? boards[0] : null;
            string? cpu = processor ?? ReadWmiValues("SELECT Name FROM Win32_Processor", item => WmiText(item, "Name"));
            var modules = ReadMemoryModules().Select(module => new MemoryKnowledge.Module(
                module.Slot, module.PartNumber, module.Type, module.ConfiguredSpeed)).ToArray();
            return new MemoryKnowledge.Configuration(board?.Manufacturer, board?.Model, cpu, modules);
        }, updateWeb: false);
    }

    private Task<string> AssistantSnapshot(CancellationToken token)
    {
        var cachedHardware = componentInventory;
        string? cachedGpu = dashboardGraphics?.Name;
        return RunInBackground(() =>
        {
            token.ThrowIfCancellationRequested();
            var hardware = cachedHardware;
            string? gpu = cachedGpu;
            try { hardware ??= ReadComponentInventory(); }
            catch (Exception ex) when (IsSystemError(ex) || ex is System.Net.NetworkInformation.NetworkInformationException)
            { System.Diagnostics.Debug.WriteLine(ex); }
            try { gpu ??= ReadGraphicsInfo().OrderByDescending(adapter => adapter.VideoMemory).FirstOrDefault()?.Name; }
            catch (Exception ex) when (IsSystemError(ex)) { System.Diagnostics.Debug.WriteLine(ex); }
            token.ThrowIfCancellationRequested();

            var current = ReadOverview(showPagefiles: false, readStorage: true, cachedDrive: null);
            return string.Join("\n", new[]
            {
                FormattableString.Invariant($"Sampled at: {DateTimeOffset.UtcNow:O}"),
                $"Windows: {hardware?.Windows ?? Environment.OSVersion.ToString()}",
                $"CPU: {hardware?.Cpu}, cores: {hardware?.Cores}, threads: {hardware?.Threads}",
                $"GPU: {gpu}",
                $"RAM total: {FormatBytes(current.Memory?.TotalBytes)}",
                $"RAM available: {FormatBytes(current.Memory?.AvailableBytes)}",
                $"Commit headroom: {FormatBytes(current.Commit?.AvailableBytes)}",
                $"Windows volume: {current.Drive?.Name}, free: {FormatBytes(current.Drive?.FreeBytes)}",
                $"Physical drives: {string.Join("; ", hardware?.Drives.Select(drive => $"{drive.Name}, {drive.Capacity}, {drive.Volumes}") ?? [])}"
            });
        }, updateWeb: false);
    }
}
