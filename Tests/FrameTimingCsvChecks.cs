using SmartResourceDispatcher.Core;

internal static class FrameTimingCsvChecks
{
    internal static void Run()
    {
        var basic = Parse("Application,ProcessID,SwapChainAddress,MsBetweenPresents\n\"game, demo.exe\",42,abc,0\n\"game, demo.exe\",42,abc,10\n\"game, demo.exe\",42,abc,10\n\"game, demo.exe\",42,abc,80\n");
        Require(basic.FrameCount == 3 && Near(basic.AverageFps, 30) && Near(basic.MedianMilliseconds, 10) &&
            Near(basic.P95Milliseconds, 73) && Near(basic.DurationSeconds, .1), "Incorrect FPS/frame-time calculation.");

        var semicolon = Parse("\"Application\";FrameTimeMs\n\"a\"\"b.exe\";16,25\n\"a\"\"b.exe\";17,75\n");
        Require(Near(semicolon.MedianMilliseconds, 17) && Near(semicolon.AverageFps, 2000.0 / 34),
            "Semicolon CSV with decimal commas or quoted fields was not parsed correctly.");

        var modern = Parse("Application\tFrameTime\nexample.exe\t16.5\nexample.exe\t17.5\n");
        Require(Near(modern.P95Milliseconds, 17.45), "Modern FrameTime format was not parsed correctly.");
        var old = Parse("Application,MsBetweenPresents\nexample.exe,16\nexample.exe,16\n");
        var dual = Parse("Application,FrameTime,MsBetweenPresents\nexample.exe,14,16\nexample.exe,14,16\n");
        var matched = FrameTimingCsv.Match(old, dual);
        Require(matched.Issue == FrameComparisonIssue.None && Near(matched.Before.AverageFps, 62.5) &&
            Near(matched.After.AverageFps, 62.5) && Near(matched.After.P95Milliseconds, 16),
            "Mixed CSV formats must compare the same timing definition.");
        matched = FrameTimingCsv.Match(modern, dual);
        Require(matched.Issue == FrameComparisonIssue.None && matched.After.Metric == FrameTimingMetric.FrameTime &&
            Near(matched.After.P95Milliseconds, 14), "Match must find a shared alternative metric.");
        Require(FrameTimingCsv.Match(old, modern).Issue == FrameComparisonIssue.Metric, "Unshared metrics cannot be compared.");
        Require(FrameTimingCsv.Match(old with { Metric = FrameTimingMetric.Unknown }, old).Issue == FrameComparisonIssue.Metric,
            "Old stored summaries without provenance cannot be compared numerically.");
        Require(FrameTimingCsv.Match(old, dual with { Application = "different.exe" }).Issue == FrameComparisonIssue.Application,
            "Different applications cannot be compared.");
        Require(FrameTimingCsv.Match(old with { DurationSeconds = 60 }, dual).Issue == FrameComparisonIssue.Duration,
            "Substantially different lengths cannot be compared.");
        string sample = "Application,MsBetweenPresents\n";
        var spiky = Parse(sample + string.Concat(Enumerable.Repeat("example.exe,15\n", 90)
            .Concat(Enumerable.Repeat("example.exe,25\n", 10))));
        var smooth = Parse(sample + string.Concat(Enumerable.Repeat("example.exe,16\n", 100)));
        Require(Near(spiky.AverageFps, smooth.AverageFps) && Near(spiky.P95Milliseconds, 25) &&
            Near(smooth.P95Milliseconds, 16), "Equal average FPS must not hide different frame-time P95.");
        Console.WriteLine("PASS shared CSV metrics and comparability");

        Reject("FPS\n25\n55\n");
        Reject("FrameTimeMs\n10\nNaN\n");
        Reject("FrameTimeMs\n10\nInfinity\n");
        Reject("FrameTimeMs\n10\n-40\n");
        Reject("FrameTimeMs\n10\n");
        Reject("Application,ProcessID,MsBetweenPresents\ngame.exe,1,10\ngame.exe,2,12\n");
        Reject("Application,SwapChainAddress,FrameTime\ngame.exe,a,10\ngame.exe,b,12\n");
        Reject("Application,FrameTime\ngame.exe,10\n\"broken,12\n");
        Reject("Application,FrameTime\ngame.exe,10\ngame.exe,12,13\n");
        Reject("FrameTimeMs\n" + new string('1', 16_385) + "\n");
    }

    private static FrameTimingSummary Parse(string csv) => FrameTimingCsv.Read(new StringReader(csv));
    private static bool Near(double actual, double expected) => Math.Abs(actual - expected) < 1e-8;

    private static void Reject(string csv)
    {
        try { Parse(csv); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Malformed or unsupported frame CSV was accepted.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
