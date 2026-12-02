using System.Globalization;
using System.Text;

namespace SmartResourceDispatcher.Core;

internal sealed record FrameTimingSummary(int FrameCount, double AverageFps, double MedianMilliseconds, double P95Milliseconds, double DurationSeconds);

internal static class FrameTimingCsv
{
    private const long MaximumBytes = 64 * 1024 * 1024;
    private const int MaximumFrames = 1_000_000;
    private const int MaximumLineLength = 16_384;

    // PresentMon exports frame intervals in MsBetweenPresents (older layouts) or
    // FrameTime (newer layouts). FrameTimeMs is also supported for simple overlays.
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
        int frameColumn = FindColumn(headers, "MsBetweenPresents", "FrameTime", "FrameTimeMs");
        int processColumn = FindColumn(headers, "ProcessID", "Application", "ProcessName");
        int swapChainColumn = FindColumn(headers, "SwapChainAddress");
        if (frameColumn < 0)
            throw new InvalidDataException("No supported frame interval column.");

        var frameTimes = new List<double>();
        double sum = 0;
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

            // Some captures omit the first interval (no preceding frame).
            string raw = fields[frameColumn].Trim();
            if (frameTimes.Count == 0 && row == 2 &&
                (raw.Length == 0 || raw.Equals("NA", StringComparison.OrdinalIgnoreCase) || raw == "0"))
                continue;
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double milliseconds) &&
                !(separator != ',' && raw.Contains(',') && !raw.Contains('.') &&
                  double.TryParse(raw.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out milliseconds)) ||
                !double.IsFinite(milliseconds) || milliseconds is < 0.01 or > 60_000)
                throw new InvalidDataException("CSV contains an invalid frame interval.");
            if (frameTimes.Count == MaximumFrames)
                throw new InvalidDataException("CSV contains too many frames.");
            ValidateStream(fields, processColumn, ref streamProcess);
            ValidateStream(fields, swapChainColumn, ref streamSwapChain);
            frameTimes.Add(milliseconds);
            sum += milliseconds;
        }

        if (frameTimes.Count < 2)
            throw new InvalidDataException("At least two frame intervals are required.");
        frameTimes.Sort();
        double Percentile(double fraction)
        {
            double index = (frameTimes.Count - 1) * fraction;
            int low = (int)index, high = (int)Math.Ceiling(index);
            return frameTimes[low] + (frameTimes[high] - frameTimes[low]) * (index - low);
        }
        return new(frameTimes.Count, 1000 * frameTimes.Count / sum, Percentile(.5), Percentile(.95), sum / 1000);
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
