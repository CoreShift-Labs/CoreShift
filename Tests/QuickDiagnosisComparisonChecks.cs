using System.Text.Json;
using SmartResourceDispatcher.Core;

internal static class QuickDiagnosisComparisonChecks
{
    internal static void Run()
    {
        var cpu = new DiagnosisCpuAccumulator();
        cpu.Add(3, 0);
        cpu.Add(1, 1);
        cpu.Add(1, 2);
        Require(cpu.Count == 2 && cpu.Average == 75 && cpu.Peak == 100,
            "System CPU usage must be weighted by counter time and ignore invalid deltas.");
        var start = DateTimeOffset.Parse("2026-12-01T12:00:00Z");
        var first = new QuickDiagnosisSample(start, 60, 2, 37, 30, 56, 31);
        var second = first with { CapturedAt = start.AddDays(1), AverageCpu = 35 };
        var baseline = new QuickDiagnosisBaseline(Guid.NewGuid(), first, "Same workload and start delay", "No settings changed");
        var pending = new QuickDiagnosisComparisonState(baseline, null);
        var restored = JsonSerializer.Deserialize<QuickDiagnosisComparisonState>(JsonSerializer.Serialize(pending));
        Require(restored == pending, "The pending baseline did not round-trip.");
        var pair = new QuickDiagnosisComparison(baseline, second, true);
        string report = pair.Describe(true);
        Require(report.Contains("37% → 35% (-2 pp)") && report.Contains("No settings changed") &&
                report.Contains("not proof"), "No-change control should report measured percentage points without claiming causation.");
        Require(!((pair with { SameConditions = false }).Describe(true)).Contains(" pp)"), "No delta expected for unconfirmed conditions.");
        var gap = second with { LongestGapSeconds = 40 };
        Require(!gap.Continuous && !gap.HasComparableMetric, "Sleep-sized gap must invalidate a run.");
        var partial = second with { CpuSamples = 4 };
        Require(!partial.ValidCpu.HasValue && partial.ValidCommit.HasValue, "Handle missing readings per metric.");
        Require(!((pair with { After = partial }).Describe(true)).Contains("-2 pp"), "Missing CPU data cannot produce a delta.");
        var noOverlap = pair with { Before = baseline with { Sample = first with { CommitSamples = 0 } }, After = partial };
        Require(!noOverlap.HasSharedMetric, "A run with no shared metric must not consume a pending baseline.");
        var mixed = pair with { After = second with { CpuCalculationVersion = DiagnosisCpuAccumulator.Version, CommitSamples = 0 } };
        Require(!mixed.HasSharedMetric && !mixed.Describe(true).Contains("-2 pp"),
            "A legacy CPU average must not produce a delta against a counter-weighted average.");
        var saved = new QuickDiagnosisComparisonState(null, pair);
        Require(JsonSerializer.Deserialize<QuickDiagnosisComparisonState>(JsonSerializer.Serialize(saved)) == saved,
            "Finished report did not round-trip.");
        Console.WriteLine("PASS diagnosis comparison persistence, missing data and no-change control");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
