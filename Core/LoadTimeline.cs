namespace SmartResourceDispatcher.Core;

internal enum OverviewSignal { Waiting, Incomplete, Commit, Ram, Storage, Cpu, Quiet }

/// <summary>One monotonic time axis for both plots. No polling of its own.</summary>
internal sealed class LoadTimeline
{
    internal readonly record struct Sample(long Time, double? Cpu, double? Ram);
    internal const int SpanMs = 60_000;
    private const int WindowMs = 10_000;
    private readonly Queue<Sample> samples = new();
    internal IEnumerable<Sample> Samples => samples;
    internal long Now { get; private set; }
    internal double? LatestCpu { get; private set; }
    internal double? RecentCpu { get; private set; }

    internal void Clear()
    {
        samples.Clear();
        LatestCpu = RecentCpu = null;
        Now = 0;
    }

    internal void Add(long now, double? cpu, PhysicalMemory? memory)
    {
        // A delayed timer or sleep should not draw a line across missing observations.
        if (samples.Count > 0 && (now < Now || now - Now > 7500))
        {
            Clear();
            cpu = null;
        }
        Now = now;
        LatestCpu = cpu;
        while (samples.Count > 0 && samples.Peek().Time < now - SpanMs)
            samples.Dequeue();
        double? ram = memory is { TotalBytes: > 0 }
            ? 100 * Math.Max(0, 1d - (double)memory.AvailableBytes / memory.TotalBytes) : null;
        samples.Enqueue(new Sample(now, cpu, ram));

        long start = now - WindowMs;
        long? previous = null;
        long observed = 0;
        double weighted = 0;
        foreach (var sample in samples)
        {
            if (sample.Time > start && previous is { } last && sample.Cpu is { } rate)
            {
                long duration = sample.Time - Math.Max(last, start);
                weighted += rate * duration;
                observed += duration;
            }
            previous = sample.Time;
        }
        RecentCpu = observed == WindowMs ? weighted / observed : null;
    }

    // Review thresholds, never an instruction to change the system.
    internal OverviewSignal Assess(PhysicalMemory? memory, MemoryCommit? commit, ulong? free, ulong? total)
    {
        if (commit is { LimitBytes: > 0 } && commit.AvailableBytes <= commit.LimitBytes / 20)
            return OverviewSignal.Commit;
        if (memory is { TotalBytes: > 0 } && memory.AvailableBytes <= memory.TotalBytes / 10)
            return OverviewSignal.Ram;
        if (free is { } bytes && total is > 0 && bytes <= Math.Min(total.Value / 10, 10UL << 30))
            return OverviewSignal.Storage;
        if (RecentCpu >= 85)
            return OverviewSignal.Cpu;
        if (commit is not { LimitBytes: > 0 } || memory is not { TotalBytes: > 0 } || total is not > 0 || free is null)
            return OverviewSignal.Incomplete;
        if (RecentCpu is null && samples.Count > 0 && Now - samples.Peek().Time >= WindowMs)
            return OverviewSignal.Incomplete;
        return RecentCpu is null ? OverviewSignal.Waiting : OverviewSignal.Quiet;
    }
}
