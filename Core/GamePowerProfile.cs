using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SmartResourceDispatcher.Core;

internal sealed class GamePowerProfile : IDisposable
{
    internal const string MutexName = @"Global\SmartResourceDispatcher.GamePowerPlan";
    private static readonly string RecoveryFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CoreShift", "game-power-recovery.txt");
    private static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private readonly Dictionary<int, Process> games = [];
    private Guid? originalPlan;
    private bool attemptedForSession;
    private bool reportedRestoreFailure;

    internal static bool IsAvailable()
    {
        uint size = 0;
        uint result = PowerReadFriendlyName(0, in HighPerformance, 0, 0, 0, ref size);
        return result is 0 or 234 && size > 0;
    }

    internal void Track(Process process)
    {
        if (games.TryGetValue(process.Id, out Process? previous))
        {
            if (!previous.HasExited)
                return;
            games.Remove(process.Id);
            previous.Dispose();
        }

        Process game = Process.GetProcessById(process.Id);
        try
        {
            // Open the handle now so a reused PID cannot keep the profile alive.
            _ = game.SafeHandle;
            if (game.StartTime == process.StartTime)
            {
                games.Add(game.Id, game);
                return;
            }
        }
        catch
        {
            game.Dispose();
            throw;
        }
        game.Dispose();
    }

    internal void Update(Action<string> report)
    {
        foreach (var (pid, game) in games)
        {
            if (!game.HasExited)
                continue;
            game.Dispose();
            games.Remove(pid);
        }

        bool onAc = GetSystemPowerStatus(out var status) && status.AcLineStatus == 1;
        if (games.Count == 0 || !onAc)
        {
            if (Restore(report))
                attemptedForSession = false;
            return;
        }

        // A plan chosen outside CoreShift supersedes our temporary change, even if the session is still active.
        if (originalPlan is not null)
        {
            try
            {
                if (ReadActivePlan() != HighPerformance)
                {
                    originalPlan = null;
                    File.Delete(RecoveryFile);
                    reportedRestoreFailure = false;
                    report(UiText.Get("План питания изменён в Windows. Сохранён текущий план."));
                }
            }
            catch (Exception ex) when (IsRecoveryError(ex))
            {
                if (!reportedRestoreFailure)
                    report(UiText.Format($"Не удалось восстановить план питания: {ex.Message}"));
                reportedRestoreFailure = true;
            }
        }

        if (attemptedForSession)
            return;

        attemptedForSession = true;
        try
        {
            Guid current = ReadActivePlan();
            if (current == HighPerformance)
                return;
            // Record the original plan before changing a machine-wide setting.
            WriteRecovery(current);
            try { Check(PowerSetActiveScheme(0, in HighPerformance)); }
            catch
            {
                if (ReadActivePlan() != HighPerformance)
                    File.Delete(RecoveryFile);
                throw;
            }
            originalPlan = current;
            report(UiText.Get("Включён план питания «Высокая производительность»."));
        }
        catch (Exception ex) when (IsRecoveryError(ex))
        {
            report(UiText.Format($"Не удалось переключить план питания: {ex.Message}"));
        }
    }

    internal bool Restore(Action<string> report)
    {
        if (originalPlan is not { } original)
            return true;

        try
        {
            if (ReadActivePlan() == HighPerformance)
            {
                Check(PowerSetActiveScheme(0, in original));
                report(UiText.Get("Восстановлен исходный план питания."));
            }
            else
            {
                report(UiText.Get("План питания изменён в Windows. Сохранён текущий план."));
            }

            File.Delete(RecoveryFile);
            originalPlan = null;
            reportedRestoreFailure = false;
            return true;
        }
        catch (Exception ex) when (IsRecoveryError(ex))
        {
            if (!reportedRestoreFailure)
                report(UiText.Format($"Не удалось восстановить план питания: {ex.Message}"));
            reportedRestoreFailure = true;
            return false;
        }
    }

    internal sealed record RecoveryPlan(Guid Original, string Name);

    internal static RecoveryPlan? ReadInterruptedPlan() => WithPowerMutex<RecoveryPlan?>(null, () =>
    {
        if (ReadRecovery() is not { } original)
            return null;
        if (!CanRecover(ReadActivePlan(), original))
        {
            File.Delete(RecoveryFile);
            return null;
        }
        return new RecoveryPlan(original, ReadPlanName(original));
    });

    internal static bool RestoreInterruptedPlan(Guid expected) => WithPowerMutex(false, () =>
    {
        if (ReadRecovery() is not { } original || original != expected)
            return false;
        if (!CanRecover(ReadActivePlan(), original))
        {
            File.Delete(RecoveryFile);
            return false;
        }
        Check(PowerSetActiveScheme(0, in original));
        File.Delete(RecoveryFile);
        return true;
    });

    internal static bool CanRecover(Guid current, Guid original) =>
        current == HighPerformance && original != HighPerformance && original != Guid.Empty;

    internal static bool IsRecoveryError(Exception ex) => ex is Win32Exception or IOException or UnauthorizedAccessException
        or System.Security.SecurityException or InvalidDataException;

    private static T WithPowerMutex<T>(T busy, Func<T> action)
    {
        using var mutex = new Mutex(false, MutexName);
        try
        {
            if (!mutex.WaitOne(0))
                return busy;
        }
        catch (AbandonedMutexException) { }

        try { return action(); }
        finally { mutex.ReleaseMutex(); }
    }

    private static Guid? ReadRecovery()
    {
        try
        {
            using var stream = new FileStream(RecoveryFile, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length != 36)
                throw new InvalidDataException(UiText.Get("Не удалось прочитать копию плана питания."));
            Span<byte> buffer = stackalloc byte[36];
            stream.ReadExactly(buffer);
            return Guid.TryParseExact(System.Text.Encoding.ASCII.GetString(buffer), "D", out var value)
                && value != Guid.Empty && value != HighPerformance
                ? value : throw new InvalidDataException(UiText.Get("Не удалось прочитать копию плана питания."));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static void WriteRecovery(Guid original)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(RecoveryFile)!);
        string pending = RecoveryFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(System.Text.Encoding.ASCII.GetBytes(original.ToString("D")));
                stream.Flush(flushToDisk: true);
            }
            File.Move(pending, RecoveryFile, overwrite: true);
        }
        finally { File.Delete(pending); }
    }

    private static string ReadPlanName(Guid scheme)
    {
        uint size = 0;
        uint status = PowerReadFriendlyName(0, in scheme, 0, 0, 0, ref size);
        if (status is not (0 or 234) || size is < 2 or > 4096)
            return scheme.ToString("D");
        var buffer = new byte[size];
        if (ReadFriendlyName(0, in scheme, 0, 0, buffer, ref size) != 0 || size > buffer.Length)
            return scheme.ToString("D");
        string name = System.Text.Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0');
        return string.IsNullOrWhiteSpace(name) ? scheme.ToString("D") : name;
    }

    [DllImport("powrprof.dll", EntryPoint = "PowerReadFriendlyName")]
    private static extern uint ReadFriendlyName(nint userRoot, in Guid schemeGuid, nint subGroup, nint setting,
        [Out] byte[] buffer, ref uint bufferSize);

    public void Dispose()
    {
        foreach (Process game in games.Values)
            game.Dispose();
        games.Clear();
    }

    private static Guid ReadActivePlan()
    {
        Check(PowerGetActiveScheme(0, out nint plan));
        try { return Marshal.PtrToStructure<Guid>(plan); }
        finally { LocalFree(plan); }
    }

    private static void Check(uint result)
    {
        if (result != 0)
            throw new Win32Exception((int)result);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(nint userRoot, out nint activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(nint userRoot, in Guid schemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadFriendlyName(nint userRoot, in Guid schemeGuid, nint subGroup, nint setting,
        nint buffer, ref uint bufferSize);
}
