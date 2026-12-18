using System.Windows;
using System.Windows.Media;
using SmartResourceDispatcher.Core;

namespace CoreShift.Desktop;

public partial class MainWindow
{
    private sealed record Mark(long Tick, DateTime Time, PhysicalMemory? Ram, SystemDrive? Drive);
    private Mark? mark;
    private OverviewSignal advice;

    private void AssistantClick(object sender, RoutedEventArgs e) => OpenAssistant();

    private void BoardDrawerChanged(object sender, RoutedEventArgs e)
    {
        if (!initialized) return;
        UpdateBoardView();
        if (BoardDrawer.IsExpanded)
        {
            if (componentInventory is null) _ = RefreshComponentsAsync();
            UpdateBoardReadings();
            _ = RefreshBoardGpuAsync();
        }
    }

    private void MarkClick(object sender, RoutedEventArgs e)
    {
        if (!MarkButton.IsEnabled || lastOverview is not { } snapshot) return;
        mark = mark is null
            ? new Mark(timeline.Now, DateTime.Now.AddMilliseconds(timeline.Now - Environment.TickCount64), snapshot.Memory, snapshot.Drive)
            : null;
        RenderAdvice(snapshot);
        DrawTrends();
        SendWebState(WebParts.Overview);
    }

    private void AdviceClick(object sender, RoutedEventArgs e)
    {
        switch (advice)
        {
            case OverviewSignal.Commit:
            case OverviewSignal.Ram: MemoryNav.IsChecked = true; break;
            case OverviewSignal.Storage: CleanNav.IsChecked = true; break;
            case OverviewSignal.Incomplete: RefreshComponentsClick(sender, e); break;
            case OverviewSignal.Cpu: OpenQuickDiagnosisClick(sender, e); break;
            default: SnapshotsNav.IsChecked = true; break;
        }
    }

    private void RenderAdvice(Overview snapshot)
    {
        var drive = snapshot.Drive;
        advice = timeline.Assess(snapshot.Memory, snapshot.Commit, drive?.FreeBytes, drive?.TotalBytes);
        var average = timeline.RecentCpu is { } rate ? $"{rate:0.#}%" : "—";
        SetChanged(CpuAverage, UiText.Format($"В среднем за 10 с · {average}"));
        var (title, reason, action) = advice switch
        {
            OverviewSignal.Commit => ("Осталось до 5% лимита выделения",
                UiText.Format($"Запас Windows — {FormatBytes(snapshot.Commit?.AvailableBytes)}. Проверьте рост памяти приложений."), "Память"),
            OverviewSignal.Ram => ("Доступно до 10% ОЗУ",
                UiText.Format($"Свободно для приложений {FormatBytes(snapshot.Memory?.AvailableBytes)}. Посмотрите, какие процессы занимают больше всего."), "Память"),
            OverviewSignal.Storage => ("Мало места на системном диске",
                UiText.Format($"Свободно {FormatBytes(drive?.FreeBytes)}. Проверьте список временных файлов перед удалением."), "Очистка"),
            OverviewSignal.Cpu => ("Высокая нагрузка на процессор",
                UiText.Format($"Средняя загрузка за 10 секунд — {average}. Минутный замер поможет найти активные процессы."), "Что тормозит ПК?"),
            OverviewSignal.Incomplete => ("Часть данных Windows недоступна",
                UiText.Get("Повторите чтение показаний перед сравнением."), "Обновить"),
            OverviewSignal.Waiting => ("Измеряем нагрузку за 10 секунд",
                UiText.Get("Можно поставить отметку, затем открыть приложение и проверить расход памяти."), "Сравнить замеры"),
            _ => ("Запас ресурсов есть",
                UiText.Format($"Доступно {FormatBytes(snapshot.Memory?.AvailableBytes)} ОЗУ. Если замечаете задержки, сравните замеры при одинаковой нагрузке."), "Сравнить замеры")
        };
        SetChanged(AdviceTitle, UiText.Get(title));
        SetChanged(AdviceReason, reason);
        if (!Equals(AdviceAction.Content, UiText.Get(action))) AdviceAction.Content = UiText.Get(action);

        MarkButton.IsEnabled = mark is not null || snapshot.Memory is not null || drive is not null;
        string caption = UiText.Get(mark is null ? "Поставить отметку" : "Снять отметку");
        if (!Equals(MarkButton.Content, caption)) MarkButton.Content = caption;
        MarkStatus.Visibility = VisibleWhen(mark is not null);
        if (mark is not { } point) return;
        string ram = point.Ram is { } beforeRam && snapshot.Memory is { } afterRam
            ? FormatGrowth((long)afterRam.AvailableBytes - (long)beforeRam.AvailableBytes) : "—";
        string disk = point.Drive is { } beforeDrive && drive?.Name == beforeDrive.Name
            ? FormatGrowth((long)drive.FreeBytes - (long)beforeDrive.FreeBytes) : "—";
        SetChanged(MarkStatus, UiText.Format($"С {point.Time:HH:mm:ss}  ·  Доступно ОЗУ {ram}  ·  Свободно на диске {disk}"));
    }

    private void ClearOverviewTrends()
    {
        timeline.Clear();
        previousCpuTimes = null;
        CpuTrendLine.Data = RamTrendLine.Data = null;
        MarkLine.Visibility = Visibility.Collapsed;
        MarkButton.IsEnabled = false;
    }

    private void TrendSizeChanged(object sender, SizeChangedEventArgs e) => DrawTrends();

    private void DrawTrends()
    {
        if (webReady || TrendPlot is null || TrendPlot.ActualWidth <= 0) return;
        double x(long tick) => (1d - (timeline.Now - tick) / (double)LoadTimeline.SpanMs) * TrendPlot.ActualWidth;
        var cpu = new StreamGeometry();
        var ram = new StreamGeometry();
        using (var cpuPath = cpu.Open())
        using (var ramPath = ram.Open())
        {
            bool cpuStarted = false, ramStarted = false;
            foreach (var sample in timeline.Samples)
            {
                void Plot(StreamGeometryContext path, double? value, ref bool started)
                {
                    if (value is null) { started = false; return; }
                    var point = new Point(x(sample.Time), 2 + (1 - value.Value / 100d) * Math.Max(0, TrendPlot.ActualHeight - 4));
                    if (started) path.LineTo(point, true, false);
                    else path.BeginFigure(point, false, false);
                    started = true;
                }
                Plot(cpuPath, sample.Cpu, ref cpuStarted);
                Plot(ramPath, sample.Ram, ref ramStarted);
            }
        }
        cpu.Freeze();
        ram.Freeze();
        CpuTrendLine.Data = cpu;
        RamTrendLine.Data = ram;
        MarkLine.Visibility = VisibleWhen(mark is { } point && timeline.Now - point.Tick is >= 0 and <= LoadTimeline.SpanMs);
        if (mark is not null) MarkLine.X1 = MarkLine.X2 = x(mark.Tick) - 1;
    }
}
