using System.Globalization;

namespace SmartResourceDispatcher.Core;

public sealed record QuickDiagnosisSample(DateTimeOffset CapturedAt, double DurationSeconds, double LongestGapSeconds,
    double? AverageCpu, int CpuSamples, double? PeakCommit, int CommitSamples, int CpuCalculationVersion = 0)
{
    public bool Continuous => DurationSeconds is >= 59.5 and <= 66 && LongestGapSeconds is > 0 and <= 6;
    public double? ValidCpu => Continuous && CpuSamples >= 24 && AverageCpu is >= 0 and <= 100 ? AverageCpu : null;
    public double? ValidCommit => Continuous && CommitSamples >= 24 && PeakCommit is >= 0 and <= 100 ? PeakCommit : null;
    public bool HasComparableMetric => ValidCpu.HasValue || ValidCommit.HasValue;
}

internal struct DiagnosisCpuAccumulator
{
    internal const int Version = 1;
    private double total, busy, peak;
    internal int Count { get; private set; }
    internal readonly double? Average => Count > 0 ? 100 * busy / total : null;
    internal readonly double? Peak => Count > 0 ? peak : null;

    internal void Add(ulong interval, ulong idle)
    {
        if (interval == 0 || idle > interval)
            return;
        ulong used = interval - idle;
        total += interval;
        busy += used;
        peak = Math.Max(peak, 100d * used / interval);
        Count++;
    }
}

public sealed record QuickDiagnosisBaseline(Guid Id, QuickDiagnosisSample Sample, string Conditions, string Change = "");
public sealed record QuickDiagnosisComparison(QuickDiagnosisBaseline Before, QuickDiagnosisSample After, bool SameConditions)
{
    public bool HasSharedMetric =>
        (SameCpuCalculation && Before.Sample.ValidCpu.HasValue && After.ValidCpu.HasValue) ||
        (Before.Sample.ValidCommit.HasValue && After.ValidCommit.HasValue);

    private bool SameCpuCalculation => Before.Sample.CpuCalculationVersion == After.CpuCalculationVersion;

    public string Describe(bool english)
    {
        string T(string ru, string en) => english ? en : ru;
        var culture = CultureInfo.GetCultureInfo(english ? "en-US" : "ru-RU");
        string Time(QuickDiagnosisSample value) => value.CapturedAt.ToLocalTime().ToString("G", culture);
        string Format(double? value) => value.HasValue ? value.Value.ToString("0.#", culture) + "%" : T("нет данных", "no data");
        var lines = new List<string>
        {
            T("CoreShift · Диагностика: до и после", "CoreShift · Diagnosis: before and after"),
            T("Изменение: ", "Change: ") + Before.Change,
            T("Условия: ", "Conditions: ") + Before.Conditions,
            T("До: ", "Before: ") + Time(Before.Sample),
            T("После: ", "After: ") + Time(After),
            ""
        };
        string Line(string title, double? before, double? after, bool comparable = true)
        {
            var result = $"{title}: {Format(before)} → {Format(after)}";
            if (SameConditions && comparable && before.HasValue && after.HasValue)
                result += $" ({(after.Value - before.Value).ToString("+0.#;-0.#;0", culture)} {T("п.п.", "pp")})";
            return result;
        }

        lines.Add(Line(T("Средняя загрузка ЦП", "Average CPU usage"), Before.Sample.ValidCpu, After.ValidCpu, SameCpuCalculation));
        if (!SameCpuCalculation)
            lines.Add(T("Загрузка ЦП рассчитана разными методами. Для сравнения ЦП нужен новый замер «До».",
                "CPU averages use different methods. A new baseline is needed to compare CPU usage."));
        lines.Add(Line(T("Пик выделенной памяти (% от лимита на момент замера)", "Peak committed memory (% of the limit during each run)"),
            Before.Sample.ValidCommit, After.ValidCommit));
        lines.Add("");
        if (!SameConditions)
            lines.Add(T("Одинаковые условия не подтверждены. Разница не рассчитана.", "Matching conditions were not confirmed. No difference is reported."));
        else if (HasSharedMetric)
            lines.Add(T("Это разница между двумя замерами, а не доказательство эффекта изменения.",
                "These are differences between two measurements, not proof of the change's effect."));
        else
            lines.Add(T("Нет метрик с достаточным числом показаний в обоих замерах.",
                "No metric has enough readings in both measurements."));
        return string.Join(Environment.NewLine, lines);
    }
}

public sealed record QuickDiagnosisComparisonState(QuickDiagnosisBaseline? Pending, QuickDiagnosisComparison? Latest)
{
    public static QuickDiagnosisComparisonState Empty { get; } = new(null, null);
}
