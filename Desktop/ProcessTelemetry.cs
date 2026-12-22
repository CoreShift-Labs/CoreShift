using System.Diagnostics;

namespace CoreShift.Desktop;

internal static class ProcessTelemetry
{
    private static readonly TimeSpan Freshness = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Retention = TimeSpan.FromSeconds(2);
    private static readonly object Gate = new();
    private static readonly Timer Expiry = new(_ => DiscardIdle());
    private static Process[]? processes;
    private static long captured;
    private static long lastUsed;

    internal static T Read<T>(Func<Process[], T> read)
    {
        lock (Gate)
        {
            if (processes is null || Stopwatch.GetElapsedTime(captured) >= Freshness)
            {
                Discard();
                captured = Stopwatch.GetTimestamp();
                processes = Process.GetProcesses();
            }
            try { return read(processes); }
            finally
            {
                lastUsed = Stopwatch.GetTimestamp();
                Expiry.Change(Retention, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private static void DiscardIdle()
    {
        lock (Gate)
        {
            if (Stopwatch.GetElapsedTime(lastUsed) >= Retention)
                Discard();
        }
    }

    private static void Discard()
    {
        if (processes is null)
            return;
        foreach (var process in processes)
            process.Dispose();
        processes = null;
    }
}
