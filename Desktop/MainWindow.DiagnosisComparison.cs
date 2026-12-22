using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using SmartResourceDispatcher.Core;

namespace CoreShift.Desktop;

public partial class MainWindow
{
    private const string DiagnosisComparisonFile = "diagnosis-comparison.json";

    private QuickDiagnosisComparisonState ReadDiagnosisComparison()
    {
        var state = localState.Read<QuickDiagnosisComparisonState>(DiagnosisComparisonFile, protect: true) ?? QuickDiagnosisComparisonState.Empty;
        if (state.Pending is { Sample: null } ||
            state.Latest is { } latest && (latest.Before?.Sample is null || latest.After is null))
            throw new System.Text.Json.JsonException("Comparison is missing measurement data.");
        return state;
    }

    private static bool IsDiagnosisStateError(Exception ex) => AppPreferences.IsFileError(ex);

    private void OpenDiagnosisComparisonClick(object sender, RoutedEventArgs e)
    {
        if (closing || quickDiagnosisOpen)
            return;
        var state = ReadDiagnosisComparisonForUi();
        if (state is null)
            return;
        if (state.Pending is null && state.Latest is null)
        {
            RunQuickDiagnosis(null);
            return;
        }

        var dialog = DiagnosisComparisonWindow(DiagnosisText("Диагностика: до и после", "Diagnosis: before and after"));
        var panel = new StackPanel { Margin = new Thickness(20) };
        dialog.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        if (state.Pending is { } pending)
        {
            panel.Children.Add(DiagnosisParagraph(DiagnosisText("Точка «До»: ", "Baseline: ") + pending.Sample.CapturedAt.ToLocalTime().ToString("g")));
            panel.Children.Add(DiagnosisParagraph(DiagnosisText("Условия: ", "Conditions: ") + pending.Conditions));
            var change = AddDiagnosisInput(panel, DiagnosisText("Что изменили? Если ничего, так и укажите.", "What changed? If nothing, say so."), pending.Change);
            var match = new CheckBox { Content = DiagnosisText("Повторю тот же сценарий в тех же условиях", "I will repeat the same workload under the same conditions"),
                Margin = new Thickness(0, 0, 0, 12) };
            panel.Children.Add(match);
            var repeat = new Button { Content = DiagnosisText("Начать повторный замер", "Start repeat measurement"), IsDefault = true, IsEnabled = change.Text.Trim().Length > 0 };
            change.TextChanged += (_, _) => repeat.IsEnabled = change.Text.Trim().Length > 0;
            panel.Children.Add(repeat);
            var discard = new Button { Content = DiagnosisText("Отменить сравнение и убрать точку «До»", "Discard pending comparison and baseline"), Margin = new Thickness(0, 8, 0, 12) };
            panel.Children.Add(discard);
            QuickDiagnosisBaseline? repeatBaseline = null;
            bool matched = false;
            repeat.Click += (_, _) =>
            {
                try
                {
                    var current = ReadDiagnosisComparison();
                    if (current.Pending?.Id != pending.Id)
                        throw new InvalidOperationException("The comparison changed.");
                    repeatBaseline = pending with { Change = change.Text.Trim() };
                    localState.Write(DiagnosisComparisonFile, current with { Pending = repeatBaseline }, protect: true);
                    matched = match.IsChecked == true;
                    dialog.DialogResult = true;
                }
                catch (Exception ex) when (IsDiagnosisStateError(ex) || ex is InvalidOperationException)
                {
                    repeatBaseline = null;
                    ShowDiagnosisStorageError(ex);
                }
            };
            discard.Click += (_, _) =>
            {
                if (MessageBox.Show(dialog, DiagnosisText("Убрать сохранённую точку «До»? Последний готовый отчёт не изменится.",
                    "Discard this baseline? The last completed report will be kept."), dialog.Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                    return;
                try
                {
                    var current = ReadDiagnosisComparison();
                    if (current.Pending?.Id != pending.Id)
                        throw new InvalidOperationException("The comparison changed.");
                    localState.Write(DiagnosisComparisonFile, current with { Pending = null }, protect: true);
                    dialog.Close();
                }
                catch (Exception ex) when (IsDiagnosisStateError(ex) || ex is InvalidOperationException) { ShowDiagnosisStorageError(ex); }
            };
            AddLatestReport(panel, state.Latest);
            if (dialog.ShowDialog() == true && repeatBaseline is not null)
                RunQuickDiagnosis(repeatBaseline, matched);
        }
        else
        {
            AddLatestReport(panel, state.Latest);
            var start = new Button { Content = DiagnosisText("Новый замер «До»", "New baseline measurement"), IsDefault = true };
            panel.Children.Add(start);
            start.Click += (_, _) => dialog.DialogResult = true;
            if (dialog.ShowDialog() == true)
                RunQuickDiagnosis(null);
        }
    }

    private void AddLatestReport(Panel panel, QuickDiagnosisComparison? latest)
    {
        if (latest is null)
            return;
        string text = latest.Describe(UiText.IsEnglish);
        panel.Children.Add(DiagnosisParagraph(text));
        var copy = new Button { Content = DiagnosisText("Скопировать сравнение (с описанием условий)", "Copy comparison (includes condition notes)"),
            Margin = new Thickness(0, 0, 0, 8) };
        copy.Click += (_, _) => CopyDiagnosisComparison(text);
        panel.Children.Add(copy);
    }

    private void CopyDiagnosisComparison(string text)
    {
        try { Clipboard.SetText(text); }
        catch (ExternalException ex) { ShowDiagnosisStorageError(ex); }
    }

    private QuickDiagnosisComparisonState? ReadDiagnosisComparisonForUi()
    {
        try { return ReadDiagnosisComparison(); }
        catch (Exception ex) when (IsDiagnosisStateError(ex))
        {
            ShowDiagnosisStorageError(ex);
            return null;
        }
    }

    private void SaveDiagnosisBaseline(QuickDiagnosisSample sample)
    {
        var state = ReadDiagnosisComparisonForUi();
        if (state is null)
            return;
        if (state.Pending is not null)
        {
            MessageBox.Show(this, DiagnosisText("Точка «До» уже сохранена. Откройте «До и после», чтобы повторить замер или начать заново.",
                "A baseline is already saved. Open Before and After to repeat it or start over."));
            return;
        }

        var dialog = DiagnosisComparisonWindow(DiagnosisText("Сохранить точку «До»", "Save baseline"));
        var panel = new StackPanel { Margin = new Thickness(20) };
        dialog.Content = panel;
        var conditions = AddDiagnosisInput(panel, DiagnosisText("Запишите, что делали во время замера. После изменения повторите то же действие.",
            "Record what you did during the measurement. Repeat the same activity after the change."), "");
        var save = new Button { Content = DiagnosisText("Сохранить", "Save"), IsDefault = true, IsEnabled = false };
        panel.Children.Add(save);
        conditions.TextChanged += (_, _) => save.IsEnabled = conditions.Text.Trim().Length > 0;
        save.Click += (_, _) =>
        {
            try
            {
                var current = ReadDiagnosisComparison();
                if (current.Pending is not null)
                    throw new InvalidOperationException("A baseline already exists.");
                localState.Write(DiagnosisComparisonFile, current with { Pending = new QuickDiagnosisBaseline(Guid.NewGuid(), sample, conditions.Text.Trim()) }, protect: true);
                dialog.DialogResult = true;
            }
            catch (Exception ex) when (IsDiagnosisStateError(ex) || ex is InvalidOperationException) { ShowDiagnosisStorageError(ex); }
        };
        if (dialog.ShowDialog() == true)
        {
            SnapshotsNav.IsChecked = true;
            SendWebState();
        }
    }

    private Window DiagnosisComparisonWindow(string title)
    {
        var window = new Window
        {
            Owner = this, Title = title, Width = 535, SizeToContent = SizeToContent.Height, MaxHeight = 640,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        window.SetResourceReference(BackgroundProperty, "Canvas");
        window.SetResourceReference(ForegroundProperty, "Text");
        return window;
    }

    private static TextBlock DiagnosisParagraph(string text) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };

    private static TextBox AddDiagnosisInput(Panel panel, string label, string value)
    {
        var input = new TextBox { Text = value, MaxLength = 300, Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(new Label { Content = DiagnosisParagraph(label), Target = input });
        AutomationProperties.SetName(input, label);
        panel.Children.Add(input);
        return input;
    }

    private void ShowDiagnosisStorageError(Exception ex)
    {
        Debug.WriteLine(ex);
        MessageBox.Show(this, DiagnosisText("Не удалось прочитать, сохранить или скопировать сравнение. Проверьте, не заняты ли файл или буфер обмена.",
            "Could not read, save, or copy the comparison. Check whether its file or the clipboard is busy."));
    }
}
