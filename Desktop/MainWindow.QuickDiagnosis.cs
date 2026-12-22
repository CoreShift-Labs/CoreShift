using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using SmartResourceDispatcher.Core;

namespace CoreShift.Desktop;

public partial class MainWindow
{
    private bool quickDiagnosisOpen;

    private void OpenQuickDiagnosisClick(object sender, RoutedEventArgs e) => RunQuickDiagnosis(null);

    private void RunQuickDiagnosis(QuickDiagnosisBaseline? baseline, bool sameConditions = false)
    {
        if (closing || quickDiagnosisOpen)
            return;

        var duration = TimeSpan.FromSeconds(60);
        var stop = new CancellationTokenSource();
        var dialog = new Window
        {
            Owner = this,
            Title = DiagnosisText("Что тормозит ПК?", "What is slowing down this PC?"),
            Width = 570,
            MinWidth = 360,
            MinHeight = 320,
            Height = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        dialog.SetResourceReference(BackgroundProperty, "Canvas");
        dialog.SetResourceReference(ForegroundProperty, "Text");

        var panel = new DockPanel { LastChildFill = true, Margin = new Thickness(20) };
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        header.Children.Add(new TextBlock
        {
            Text = DiagnosisText(
                "В течение минуты пользуйтесь ПК как обычно или повторите действие, при котором он тормозит. CoreShift ничего не меняет в Windows.",
                "For one minute, use the PC as usual or repeat the action that feels slow. CoreShift does not change Windows settings."),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });

        var progress = new ProgressBar { Minimum = 0, Maximum = duration.TotalSeconds, Height = 6 };
        AutomationProperties.SetName(progress, DiagnosisText("Ход замера", "Measurement progress"));
        header.Children.Add(progress);
        var status = new TextBlock
        {
            Text = DiagnosisText("Начинаем замер…", "Starting measurement…"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 8)
        };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        header.Children.Add(status);

        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Add(actions);
        var copy = new Button
        {
            Content = UiText.Get("Скопировать для публикации"),
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 4, 8, 0)
        };
        var next = new Button { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 8, 0) };
        var close = new Button
        {
            Content = DiagnosisText("Отменить замер", "Cancel measurement"),
            IsCancel = true,
            Margin = new Thickness(0, 4, 0, 0),
            MinWidth = 88
        };
        var compare = new Button { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 8, 0) };
        actions.Children.Add(copy);
        actions.Children.Add(compare);
        actions.Children.Add(next);
        actions.Children.Add(close);

        var report = new TextBox
        {
            IsReadOnly = true,
            IsReadOnlyCaretVisible = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 0, 0, 12),
            Visibility = Visibility.Collapsed,
            Padding = new Thickness(8)
        };
        report.SetResourceReference(BackgroundProperty, "Panel");
        report.SetResourceReference(ForegroundProperty, "Text");
        report.SetResourceReference(BorderBrushProperty, "Line");
        AutomationProperties.SetName(report, DiagnosisText("Результаты замера", "Measurement results"));
        panel.Children.Add(report);
        dialog.Content = panel;

        bool disposed = false;
        bool started = false;
        bool finished = false;
        Action? openNext = null;
        void OfferNext(string label, Action navigate)
        {
            next.Content = label;
            next.Click += (_, _) => { openNext = navigate; dialog.Close(); };
            next.Visibility = Visibility.Visible;
        }

        dialog.Closed += (_, _) =>
        {
            disposed = true;
            if (!finished)
                stop.Cancel();
            if (!started)
                stop.Dispose();
        };
        dialog.Loaded += async (_, _) =>
        {
            if (started || disposed)
                return;
            started = true;
            try
            {
                var updates = new Progress<TimeSpan>(elapsed =>
                {
                    if (disposed || finished)
                        return;
                    progress.Value = elapsed.TotalSeconds;
                    int remaining = (int)Math.Ceiling((duration - elapsed).TotalSeconds);
                    status.Text = DiagnosisText($"Осталось: {Math.Max(0, remaining)} с", $"Remaining: {Math.Max(0, remaining)} s");
                });
                var result = await Task.Run(() => SampleQuickDiagnosisAsync(duration, updates, stop.Token), stop.Token);
                if (disposed)
                    return;
                if (!result.Sample.Continuous)
                {
                    status.Text = DiagnosisText("Замер прерван: слишком большой перерыв между показаниями. Сохранённая точка «До» не изменена.",
                        "Measurement interrupted by a gap in readings. Any saved baseline was kept.");
                    return;
                }

                report.Text = DescribeQuickDiagnosis(result, duration);
                var comparison = baseline is null ? null : new QuickDiagnosisComparison(baseline, result.Sample, sameConditions);
                if (comparison is { HasSharedMetric: true })
                {
                    string comparisonText = comparison.Describe(UiText.IsEnglish);
                    report.Text = comparisonText;
                    compare.Content = DiagnosisText("Скопировать сравнение", "Copy comparison");
                    compare.Click += (_, _) => CopyDiagnosisComparison(comparisonText);
                    compare.Visibility = Visibility.Visible;
                    try
                    {
                        var current = ReadDiagnosisComparison();
                        if (current.Pending?.Id != comparison.Before.Id)
                            throw new InvalidOperationException("The comparison changed.");
                        localState.Write(DiagnosisComparisonFile, new QuickDiagnosisComparisonState(null, comparison), protect: true);
                    }
                    catch (Exception ex) when (IsDiagnosisStateError(ex) || ex is InvalidOperationException)
                    {
                        Debug.WriteLine(ex);
                        report.Text += Environment.NewLine + Environment.NewLine +
                            DiagnosisText("Не удалось сохранить сравнение. Скопируйте его перед закрытием.",
                                "Could not save the comparison. Copy it before closing.");
                    }
                }
                else if (baseline is not null)
                {
                    report.Text += Environment.NewLine + Environment.NewLine +
                        DiagnosisText("Нет показателя с достаточным числом показаний в обоих замерах. Точка «До» сохранена.",
                            "No metric has enough readings in both runs. The baseline was kept.");
                }
                else if (result.Sample.HasComparableMetric)
                {
                    compare.Content = DiagnosisText("Сохранить как «До»", "Save as baseline");
                    compare.Click += (_, _) => { openNext = () => SaveDiagnosisBaseline(result.Sample); dialog.Close(); };
                    compare.Visibility = Visibility.Visible;
                }
                report.Visibility = Visibility.Visible;
                progress.Value = duration.TotalSeconds;
                status.Text = DiagnosisText("Замер завершён", "Measurement complete");
                copy.Click += (_, _) =>
                {
                    try
                    {
                        Clipboard.SetText(DescribeQuickDiagnosis(result, duration, forSharing: true));
                        SetStatus(status, UiText.Get("Отчёт скопирован."));
                    }
                    catch (ExternalException)
                    {
                        SetStatus(status, UiText.Get("Буфер обмена занят. Попробуйте скопировать отчёт ещё раз."), error: true);
                    }
                };
                copy.Visibility = Visibility.Visible;
                if (result.CommitSamples >= 10 && result.HighCommitSamples >= 3)
                {
                    OfferNext(DiagnosisText("Открыть файл подкачки", "Open paging file settings"), () =>
                    {
                        MemoryNav.IsChecked = true;
                        BringControlIntoView(MemoryPagefileCard);
                        SendWebState();
                    });
                }
                else if (result.MemoryGrowth.Length > 0)
                {
                    OfferNext(DiagnosisText("Открыть список процессов", "Open process list"), () =>
                    {
                        OpenProcessSearch("");
                        SendWebState();
                    });
                }
                else if (result.CpuSampleCount >= 10 && (result.AverageCpu >= 80 || result.PeakCpu >= 95))
                {
                    OfferNext(UiText.Get("Открыть Диспетчер задач Windows"), () =>
                    {
                        TweaksNav.IsChecked = true;
                        OpenStartupImpactClick(TweaksNav, new RoutedEventArgs());
                        SendWebState();
                    });
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
            {
                Debug.WriteLine(ex);
                if (!disposed)
                    status.Text = DiagnosisText("Не удалось выполнить замер.", "Could not complete the measurement.");
            }
            finally
            {
                finished = true;
                stop.Dispose();
                if (!disposed)
                    close.Content = DiagnosisText("Закрыть", "Close");
            }
        };
        quickDiagnosisOpen = true;
        try { dialog.ShowDialog(); }
        finally { quickDiagnosisOpen = false; }
        if (!closing)
            openNext?.Invoke();
    }

    private readonly record struct DiagnosisProcessKey(int Pid, long StartedUtcTicks);
    private readonly record struct DiagnosisProcessReading(string Name, TimeSpan CpuTime, long PrivateBytes);
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct DiagnosisFileTime
    {
        private readonly uint low;
        private readonly uint high;
        internal ulong Ticks => ((ulong)high << 32) | low;
    }
    private readonly record struct DiagnosisSystemTimes(ulong Idle, ulong Kernel, ulong User);

    private sealed class DiagnosisProcessTrend(string name, int firstIndex, long privateBytes)
    {
        internal string Name { get; } = name;
        internal int FirstIndex { get; } = firstIndex;
        internal int LastIndex { get; set; } = firstIndex;
        internal int Sightings { get; set; } = 1;
        internal long FirstPrivateBytes { get; } = privateBytes;
        internal long LastPrivateBytes { get; set; } = privateBytes;
        internal double CpuSeconds { get; set; }
    }

    private sealed record DiagnosisCpuFinding(string Name, int Pid, double Percent);
    private sealed record DiagnosisMemoryFinding(string Name, int Pid, long GrowthBytes);
    private sealed record DiagnosisResult(double? AverageCpu, double? PeakCpu, int CpuSampleCount,
        DiagnosisCpuFinding[] CpuProcesses, DiagnosisMemoryFinding[] MemoryGrowth, int ObservedProcesses,
        int PartialProcessSamples, double? PeakCommit, int HighCommitSamples, int CommitSamples, QuickDiagnosisSample Sample);

    private static async Task<DiagnosisResult> SampleQuickDiagnosisAsync(TimeSpan duration, IProgress<TimeSpan> progress,
        CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        var previous = new Dictionary<DiagnosisProcessKey, DiagnosisProcessReading>();
        var trends = new Dictionary<DiagnosisProcessKey, DiagnosisProcessTrend>();
        var cpuSamples = new DiagnosisCpuAccumulator();
        DiagnosisSystemTimes? previousSystem = null;
        int highCommit = 0, commitSamples = 0, partialProcessSamples = 0, sampleIndex = 0;
        double peakCommit = 0;
        TimeSpan firstSample = watch.Elapsed, lastSample = firstSample;
        double longestGap = 0;

        while (true)
        {
            token.ThrowIfCancellationRequested();
            var previousSample = lastSample;
            lastSample = watch.Elapsed;
            if (sampleIndex > 0)
                longestGap = Math.Max(longestGap, (lastSample - previousSample).TotalSeconds);
            if (ReadDiagnosisSystemTimes() is { } system)
            {
                if (previousSystem is { } prior && system.Kernel >= prior.Kernel &&
                    system.User >= prior.User && system.Idle >= prior.Idle)
                {
                    ulong total = (system.Kernel - prior.Kernel) + (system.User - prior.User);
                    ulong idle = system.Idle - prior.Idle;
                    cpuSamples.Add(total, idle);
                }
                previousSystem = system;
            }
            else
                previousSystem = null;

            try
            {
                var commit = MemoryAndPagefileManager.ReadCommit();
                if (commit.LimitBytes > 0)
                {
                    double percent = 100d * commit.CurrentBytes / commit.LimitBytes;
                    peakCommit = Math.Max(peakCommit, percent);
                    commitSamples++;
                    if (percent >= 90)
                        highCommit++;
                }
            }
            catch (Win32Exception ex) { Debug.WriteLine(ex.Message); }

            bool skipped = false;
            var current = ProcessTelemetry.Read(processes =>
            {
                var readings = new Dictionary<DiagnosisProcessKey, DiagnosisProcessReading>();
                foreach (var process in processes)
                {
                    token.ThrowIfCancellationRequested();
                    if (process.Id is 0 or 4 || process.Id == Environment.ProcessId)
                        continue; // Idle, System and the measuring application aren't user-app findings.
                    try
                    {
                        var key = new DiagnosisProcessKey(process.Id, process.StartTime.ToUniversalTime().Ticks);
                        var reading = new DiagnosisProcessReading(process.ProcessName, process.TotalProcessorTime,
                            process.PrivateMemorySize64);
                        readings[key] = reading;
                        if (!trends.TryGetValue(key, out var trend))
                        {
                            trends[key] = new DiagnosisProcessTrend(reading.Name, sampleIndex, reading.PrivateBytes);
                            continue;
                        }
                        trend.LastIndex = sampleIndex;
                        trend.Sightings++;
                        trend.LastPrivateBytes = reading.PrivateBytes;
                        if (previous.TryGetValue(key, out var prior) && reading.CpuTime >= prior.CpuTime)
                            trend.CpuSeconds += (reading.CpuTime - prior.CpuTime).TotalSeconds;
                    }
                    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
                    {
                        skipped = true;
                    }
                }
                return readings;
            });

            if (skipped)
                partialProcessSamples++;
            previous = current;
            progress.Report(watch.Elapsed);
            if (lastSample >= duration)
                break;
            sampleIndex++;
            var next = TimeSpan.FromSeconds(sampleIndex * 2d);
            var delay = (next < duration ? next : duration) - watch.Elapsed;
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, token).ConfigureAwait(false);
        }

        int processors = GetActiveProcessorCount(ushort.MaxValue) is > 0 and var count ? (int)count : Environment.ProcessorCount;
        double capacity = Math.Max(1d, (lastSample - firstSample).TotalSeconds) * Math.Max(1, processors);
        var cpu = trends.Where(pair => pair.Value.CpuSeconds > 0)
            .Select(pair => new DiagnosisCpuFinding(pair.Value.Name, pair.Key.Pid,
                Math.Min(100, pair.Value.CpuSeconds * 100 / capacity)))
            .Where(item => item.Percent >= 1)
            .OrderByDescending(item => item.Percent).Take(3).ToArray();
        var memory = trends.Where(pair => pair.Value.Sightings >= 5 &&
            pair.Value.LastIndex - pair.Value.FirstIndex >= 5 &&
            pair.Value.LastIndex == sampleIndex &&
            pair.Value.LastPrivateBytes - pair.Value.FirstPrivateBytes >= 64L * 1024 * 1024)
            .Select(pair => new DiagnosisMemoryFinding(pair.Value.Name, pair.Key.Pid,
                pair.Value.LastPrivateBytes - pair.Value.FirstPrivateBytes))
            .OrderByDescending(item => item.GrowthBytes).Take(3).ToArray();

        double? measuredCommit = commitSamples > 0 ? peakCommit : null;
        var sample = new QuickDiagnosisSample(DateTimeOffset.UtcNow, (lastSample - firstSample).TotalSeconds,
            longestGap, cpuSamples.Average, cpuSamples.Count, measuredCommit, commitSamples, DiagnosisCpuAccumulator.Version);
        return new DiagnosisResult(cpuSamples.Average, cpuSamples.Peak, cpuSamples.Count, cpu, memory,
            trends.Count, partialProcessSamples, measuredCommit, highCommit, commitSamples, sample);
    }

    private static string DescribeQuickDiagnosis(DiagnosisResult result, TimeSpan duration, bool forSharing = false)
    {
        var lines = new List<string>
        {
            DiagnosisText($"Замер • {duration.TotalSeconds:0} с", $"Measurement • {duration.TotalSeconds:0} s")
        };
        if (result.CpuSampleCount < 10 || result.CommitSamples < 10 || result.ObservedProcesses == 0)
            lines.Add(DiagnosisText("Часть показателей недоступна. По этому замеру нельзя уверенно исключить нагрузку.",
                "Some readings are unavailable. This measurement cannot reliably rule out load."));
        else if (!(result.AverageCpu >= 80 || result.PeakCpu >= 95 || result.HighCommitSamples >= 3 || result.MemoryGrowth.Length > 0))
            lines.Add(DiagnosisText("За минуту не заметили высокой загрузки ЦП, заметного роста памяти процессов или длительного приближения к лимиту памяти. Это не исключает другие причины.",
                "Over one minute, no high CPU load, notable process memory growth, or prolonged pressure on the commit limit was observed. Other causes are still possible."));
        else
            lines.Add(DiagnosisText("Есть признаки нагрузки. Это наблюдения, не доказательство причины замедления.",
                "There are signs of load. These are observations, not proof of what caused the slowdown."));

        lines.Add("");
        lines.Add(result.AverageCpu is { } average && result.PeakCpu is { } peak
            ? DiagnosisText($"Загрузка ЦП: в среднем {average:0}%, пик {peak:0}%.",
                $"CPU usage: {average:0}% average, {peak:0}% peak.")
            : DiagnosisText("Загрузка ЦП: нет данных.", "CPU usage: no data."));
        if (!forSharing && result.CpuProcesses.Length > 0)
        {
            lines.Add(DiagnosisText("Процессы с наибольшей загрузкой ЦП за минуту:", "Highest measured process CPU use over the minute:"));
            lines.AddRange(result.CpuProcesses.Select(item => $"• {item.Name} (PID {item.Pid}) · {item.Percent:0.#}%"));
        }

        lines.Add("");
        if (result.PeakCommit is { } commit)
            lines.Add(DiagnosisText($"Выделенная память: пик {commit:0}% от лимита, у отметки 90% и выше — {result.HighCommitSamples} из {result.CommitSamples} замеров.",
                $"Committed memory: {commit:0}% of the limit at peak; 90% or higher in {result.HighCommitSamples} of {result.CommitSamples} samples."));
        else
            lines.Add(DiagnosisText("Выделенная память: нет данных.", "Committed memory: no data."));

        if (!forSharing && result.MemoryGrowth.Length > 0)
        {
            lines.Add("");
            lines.Add(DiagnosisText("Процессы с наибольшим ростом собственной памяти:", "Largest measured growth in private process memory:"));
            lines.AddRange(result.MemoryGrowth.Select(item => $"• {item.Name} (PID {item.Pid}) · +{DiskCleaner.FormatBytes(item.GrowthBytes)}"));
        }

        if (forSharing)
        {
            lines.Add(DiagnosisText($"Замеры ЦП: {result.CpuSampleCount}. Замеры выделенной памяти: {result.CommitSamples}.",
                $"CPU samples: {result.CpuSampleCount}. Committed memory samples: {result.CommitSamples}."));
            if (result.MemoryGrowth.FirstOrDefault() is { } largest)
                lines.Add(DiagnosisText($"Наибольший рост памяти процесса: +{DiskCleaner.FormatBytes(largest.GrowthBytes)}.",
                    $"Largest process memory increase: +{DiskCleaner.FormatBytes(largest.GrowthBytes)}."));
        }

        if (result.PartialProcessSamples > 0)
        {
            lines.Add("");
            lines.Add(DiagnosisText("Некоторые процессы завершились во время замера или были недоступны. Список может быть неполным.",
                "Some processes exited during measurement or were inaccessible. The list can be incomplete."));
        }
        lines.Add("");
        lines.Add(DiagnosisText("Проверены ЦП и память. Накопитель, сеть и видеокарта этим замером не проверяются.",
            "CPU and memory were checked. Storage, network, and GPU were not measured."));
        return string.Join(Environment.NewLine, lines);
    }

    private static string DiagnosisText(string russian, string english) => UiText.IsEnglish ? english : russian;
    private static DiagnosisSystemTimes? ReadDiagnosisSystemTimes() =>
        GetDiagnosisSystemTimes(out var idle, out var kernel, out var user)
            ? new DiagnosisSystemTimes(idle.Ticks, kernel.Ticks, user.Ticks) : null;

    [DllImport("kernel32.dll", EntryPoint = "GetSystemTimes", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiagnosisSystemTimes(out DiagnosisFileTime idle, out DiagnosisFileTime kernel,
        out DiagnosisFileTime user);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetActiveProcessorCount(ushort groupNumber);
}
