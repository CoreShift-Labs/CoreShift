using System.Globalization;
using System.Text;

namespace SmartResourceDispatcher.Core;

internal enum FrameTimingMetric { Unknown, MsBetweenPresents, FrameTime, FrameTimeMs }
internal enum FrameComparisonIssue { None, Metric, Application, Duration }

internal sealed record FrameTimingSummary(int FrameCount, double AverageFps, double MedianMilliseconds, double P95Milliseconds,
    double DurationSeconds, FrameTimingMetric Metric = FrameTimingMetric.Unknown, string? Application = null,
    FrameTimingSummary[]? Alternatives = null)
{
    internal IEnumerable<FrameTimingSummary> Measurements() => new[] { this }.Concat(Alternatives ?? []);
}

internal static class FrameTimingCsv
{
    private const long MaximumBytes = 64 * 1024 * 1024;
    private const int MaximumFrames = 1_000_000;
    private const int MaximumLineLength = 16_384;

    private static readonly FrameTimingMetric[] MetricColumns =
        [FrameTimingMetric.MsBetweenPresents, FrameTimingMetric.FrameTime, FrameTimingMetric.FrameTimeMs];

    private sealed class MetricReadings(FrameTimingMetric metric, int column)
    {
        internal FrameTimingMetric Metric { get; } = metric;
        internal int Column { get; } = column;
        internal List<double> Intervals { get; } = [];
        internal bool Invalid { get; set; }
    }

    // Keep Present() intervals, CPU frame intervals and generic overlay intervals distinct.
    // When both sides have multiple columns, choose the same metric for both.
    internal static FrameTimingSummary ReadFile(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length == 0 || stream.Length > MaximumBytes)
            throw new InvalidDataException("CSV file size is outside the supported range.");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return Read(reader);
    }

    internal static FrameTimingSummary Read(TextReader reader)
    {
        string? headerLine = reader.ReadLine();
        if (headerLine is null || headerLine.Length > MaximumLineLength)
            throw new InvalidDataException("CSV header is missing or too long.");

        char separator = DetectSeparator(headerLine);
        var headers = Split(headerLine, separator);
        var timingColumns = MetricColumns.Select(metric => (Metric: metric, Column: FindColumn(headers, metric.ToString())))
            .Where(item => item.Column >= 0).ToArray();
        int processColumn = FindColumn(headers, "ProcessID", "Application", "ProcessName");
        int swapChainColumn = FindColumn(headers, "SwapChainAddress");
        if (timingColumns.Length == 0)
            throw new InvalidDataException("No supported frame interval column.");
        var candidates = timingColumns.Select(item => new MetricReadings(item.Metric, item.Column)).ToArray();
        int appColumn = FindColumn(headers, "Application", "ProcessName");
        string? appName = null;
        int frameRows = 0;
        string? streamProcess = null, streamSwapChain = null;
        for (int row = 2; reader.ReadLine() is { } line; row++)
        {
            if (line.Length > MaximumLineLength)
                throw new InvalidDataException("CSV row is too long.");
            if (string.IsNullOrWhiteSpace(line))
                continue;
            var fields = Split(line, separator);
            if (fields.Count != headers.Count)
                throw new InvalidDataException("CSV row has an inconsistent field count.");

            if (++frameRows > MaximumFrames + 1)
                throw new InvalidDataException("CSV contains too many frames.");
            ValidateStream(fields, processColumn, ref streamProcess);
            ValidateStream(fields, swapChainColumn, ref streamSwapChain);
            ValidateStream(fields, appColumn, ref appName);
            foreach (var candidate in candidates)
            {
                if (candidate.Invalid)
                    continue;
                // A capture may omit this metric on the first frame.
                string raw = fields[candidate.Column].Trim();
                if (frameRows == 1 &&
                    (raw.Length == 0 || raw.Equals("NA", StringComparison.OrdinalIgnoreCase) || raw == "0"))
                    continue;
                if ((!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double milliseconds) &&
                    !(separator != ',' && raw.Contains(',') && !raw.Contains('.') &&
                      double.TryParse(raw.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out milliseconds))) ||
                    !double.IsFinite(milliseconds) || milliseconds is < 0.01 or > 60_000)
                {
                    candidate.Invalid = true;
                    candidate.Intervals.Clear();
                    continue;
                }
                candidate.Intervals.Add(milliseconds);
            }
        }

        var measurements = candidates.Where(candidate => !candidate.Invalid && candidate.Intervals.Count is >= 2 and <= MaximumFrames)
            .Select(candidate => Summarize(candidate, string.IsNullOrWhiteSpace(appName) ? null : appName)).ToArray();
        if (measurements.Length == 0)
            throw new InvalidDataException("At least two valid frame intervals of the same metric are required.");
        return measurements[0] with { Alternatives = measurements.Length > 1 ? measurements[1..] : null };
    }

    private static FrameTimingSummary Summarize(MetricReadings candidate, string? appName)
    {
        var frameTimes = candidate.Intervals;
        double sum = frameTimes.Sum();
        frameTimes.Sort();
        double Percentile(double fraction)
        {
            double index = (frameTimes.Count - 1) * fraction;
            int low = (int)index, high = (int)Math.Ceiling(index);
            return frameTimes[low] + (frameTimes[high] - frameTimes[low]) * (index - low);
        }
        return new(frameTimes.Count, 1000 * frameTimes.Count / sum, Percentile(.5), Percentile(.95), sum / 1000, candidate.Metric, appName);
    }

    internal static (FrameTimingSummary Before, FrameTimingSummary After, FrameComparisonIssue Issue) Match(
        FrameTimingSummary before, FrameTimingSummary after)
    {
        if (!string.IsNullOrWhiteSpace(before.Application) && !string.IsNullOrWhiteSpace(after.Application) &&
            !string.Equals(before.Application, after.Application, StringComparison.OrdinalIgnoreCase))
            return (before, after, FrameComparisonIssue.Application);
        foreach (var metric in MetricColumns)
        {
            var left = before.Measurements().FirstOrDefault(item => item.Metric == metric);
            var right = after.Measurements().FirstOrDefault(item => item.Metric == metric);
            if (left is null || right is null)
                continue;
            var tolerance = Math.Max(1, 0.15 * Math.Max(left.DurationSeconds, right.DurationSeconds));
            var durationDifference = Math.Abs(left.DurationSeconds - right.DurationSeconds);
            return (left, right, durationDifference > tolerance ? FrameComparisonIssue.Duration : FrameComparisonIssue.None);
        }
        return (before, after, FrameComparisonIssue.Metric);
    }

    private static int FindColumn(IReadOnlyList<string> headers, params string[] names)
    {
        foreach (string name in names)
            for (int index = 0; index < headers.Count; index++)
                if (name.Equals(headers[index].Trim(), StringComparison.OrdinalIgnoreCase))
                    return index;
        return -1;
    }

    private static void ValidateStream(IReadOnlyList<string> fields, int column, ref string? stream)
    {
        if (column < 0)
            return;
        string value = fields[column].Trim();
        stream ??= value;
        if (!value.Equals(stream, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("CSV contains more than one process or presentation stream.");
    }

    private static char DetectSeparator(string line)
    {
        bool quoted = false;
        foreach (char ch in line)
        {
            if (ch == '"')
                quoted = !quoted;
            else if (!quoted && ch is ',' or ';' or '\t')
                return ch;
        }
        return ',';
    }

    private static List<string> Split(string line, char separator)
    {
        var result = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;
        bool endedQuote = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (quoted)
            {
                if (ch != '"')
                    field.Append(ch);
                else if (i + 1 < line.Length && line[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    quoted = false;
                    endedQuote = true;
                }
            }
            else if (ch == separator)
            {
                result.Add(field.ToString());
                field.Clear();
                endedQuote = false;
            }
            else if (ch == '"' && field.Length == 0 && !endedQuote)
                quoted = true;
            else if (ch == '"' || endedQuote && !char.IsWhiteSpace(ch))
                throw new InvalidDataException("CSV contains a malformed quoted field.");
            else if (!endedQuote)
                field.Append(ch);
        }
        if (quoted)
            throw new InvalidDataException("CSV contains an unclosed quoted field.");
        result.Add(field.ToString());
        return result;
    }
}
