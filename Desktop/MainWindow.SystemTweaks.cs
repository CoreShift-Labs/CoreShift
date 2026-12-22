using System.Globalization;
using System.Windows;
using SmartResourceDispatcher.Core;

namespace CoreShift.Desktop;

public partial class MainWindow
{
    private PagefileIncrease.State? pagefileTweak;
    private bool workingWithPagefile;
    private bool workingWithWindowEffects;

    private async Task RefreshPagefileTweakAsync()
    {
        if (workingWithPagefile)
            return;

        workingWithPagefile = true;
        SetPagefileControls(false, false);
        try { await ReadPagefileTweakAsync(); }
        finally { workingWithPagefile = false; }
    }

    private async Task ReadPagefileTweakAsync()
    {
        try
        {
            pagefileTweak = await RunInBackground(PagefileIncrease.Read);
            var state = pagefileTweak;
            string detail = state.Issue ?? UiText.Get("Параметры файла подкачки недоступны.");
            if (state.File is { } file)
            {
                string sizes = file.Automatic ? UiText.Get("размер управляется Windows")
                    : file.Initial == 0 ? UiText.Get("планируется новый файл") : UiText.Format($"задано {file.Initial:N0}–{file.Maximum:N0} МБ");
                detail = UiText.Format($"{file.Path} · {sizes} · выделено {file.Allocated:N0} МБ · свободно {DiskCleaner.FormatBytes((long)state.FreeBytes)}.");
                if (state.Issue is not null && !state.HasBackup)
                    detail += $" {state.Issue}";
            }

            PagefileTweakState.Text = detail;
            uint initial = state.HasBackup ? state.File?.Initial ?? 0 : state.SuggestedInitial;
            uint maximum = state.HasBackup ? state.File?.Maximum ?? 0 : state.SuggestedMaximum;
            PagefileInitialValue.Text = initial == 0 ? "" : initial.ToString(CultureInfo.CurrentCulture);
            PagefileMaximumValue.Text = maximum == 0 ? "" : maximum.ToString(CultureInfo.CurrentCulture);
            SetPagefileControls(state.Issue is null && !state.HasBackup, state.HasBackup);
        }
        catch (Exception ex) when (IsSystemError(ex))
        {
            pagefileTweak = null;
            PagefileTweakState.Text = UiText.Format($"Не удалось прочитать параметры файла подкачки. {ex.Message}");
            SetPagefileControls(false, false);
        }
    }

    private void SetPagefileControls(bool canApply, bool canRestore)
    {
        PagefileInitialValue.IsEnabled = canApply;
        PagefileMaximumValue.IsEnabled = canApply;
        ApplyPagefileButton.IsEnabled = canApply;
        RestorePagefileButton.IsEnabled = canRestore;
    }

    private async void ApplyPagefileClick(object sender, RoutedEventArgs e)
    {
        if (workingWithPagefile || pagefileTweak is not { File: { } file } state)
            return;

        if (!uint.TryParse(PagefileInitialValue.Text.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out uint initial) ||
            !uint.TryParse(PagefileMaximumValue.Text.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out uint maximum) ||
            !state.Accepts(initial, maximum))
        {
            PagefileTweakStatus.Visibility = Visibility.Visible;
            SetStatus(PagefileTweakStatus, UiText.Format($"Начальный размер: {state.Minimum:N0}–{state.Capacity:N0} МБ. Максимальный: не ниже начального размера и {state.MinimumMaximum:N0} МБ, не выше {state.Capacity:N0} МБ."), error: true);
            return;
        }

        if (Confirm(UiText.Get("Увеличение файла подкачки"), UiText.Format($"Для {file.Path} будет задан размер от {initial:N0} до {maximum:N0} МБ. ") +
                UiText.Get("При расчёте оставлено 2 ГБ свободного места. Изменения вступят в силу после перезагрузки Windows."), UiText.Get("Применить")))
            await ChangePagefileAsync(initial, maximum, restore: false, file.Path);
    }

    private async void RestorePagefileClick(object sender, RoutedEventArgs e) =>
        await ChangePagefileAsync(0, 0, restore: true, expectedPath: null);

    private async Task ChangePagefileAsync(uint initial, uint maximum, bool restore, string? expectedPath)
    {
        if (workingWithPagefile)
            return;

        workingWithPagefile = true;
        SetPagefileControls(false, false);
        PagefileTweakStatus.Visibility = Visibility.Visible;
        SetStatus(PagefileTweakStatus, UiText.Get("Обновляем параметры файла подкачки…"));
        try
        {
            bool changed = await ChangePagefileWithPrivilegesAsync(initial, maximum, restore, expectedPath);
            SetStatus(PagefileTweakStatus, (restore, changed) switch
            {
                (false, true) => UiText.Get("Новый размер сохранён. Перезагрузите Windows."),
                (true, true) => UiText.Get("Исходные параметры восстановлены. Перезагрузите Windows."),
                _ => UiText.Get("Сохранённая настройка отсутствует.")
            });
        }
        catch (Exception ex) when (IsSystemError(ex))
        {
            SetStatus(PagefileTweakStatus, ex.Message, error: true);
        }
        finally
        {
            if (!closing)
                await ReadPagefileTweakAsync();
            workingWithPagefile = false;
        }
    }

    private async Task RefreshWindowEffectsAsync()
    {
        if (workingWithWindowEffects)
            return;

        workingWithWindowEffects = true;
        SetWindowEffectsControls(false, false);
        try { await ReadWindowEffectsAsync(); }
        finally { workingWithWindowEffects = false; }
    }

    private async Task ReadWindowEffectsAsync()
    {
        try
        {
            var (optimized, hasBackup) = await RunInBackground(WindowEffects.Read);
            WindowEffectsState.Text = optimized ? UiText.Get("Перечисленные эффекты отключены.")
                : hasBackup ? UiText.Get("Часть эффектов включена. Исходные значения сохранены.") : UiText.Get("Некоторые визуальные эффекты включены.");
            SetWindowEffectsControls(!optimized && !hasBackup, hasBackup);
        }
        catch (Exception ex) when (IsSystemError(ex))
        {
            WindowEffectsState.Text = UiText.Format($"Не удалось прочитать визуальные настройки. {ex.Message}");
            SetWindowEffectsControls(false, false);
        }
    }

    private void SetWindowEffectsControls(bool canApply, bool canRestore)
    {
        ApplyWindowEffectsButton.IsEnabled = canApply;
        RestoreWindowEffectsButton.IsEnabled = canRestore;
    }

    private async void ApplyWindowEffectsClick(object sender, RoutedEventArgs e) => await ChangeWindowEffectsAsync(restore: false);

    private async void RestoreWindowEffectsClick(object sender, RoutedEventArgs e) => await ChangeWindowEffectsAsync(restore: true);

    private async Task<(string Message, bool Error)> ChangeWindowEffectsAsync(bool restore)
    {
        if (workingWithWindowEffects)
            return (UiText.Get("Другая операция с визуальными эффектами ещё выполняется."), true);

        workingWithWindowEffects = true;
        SetWindowEffectsControls(false, false);
        WindowEffectsStatus.Visibility = Visibility.Visible;
        SetStatus(WindowEffectsStatus, UiText.Get("Обновляем визуальные настройки…"));
        try
        {
            bool changed = await RunInBackground(() => WindowEffects.Change(restore));
            string message = (restore, changed) switch
            {
                (false, true) => UiText.Get("Визуальные эффекты отключены."),
                (true, true) => UiText.Get("Исходные визуальные параметры восстановлены."),
                (true, false) => UiText.Get("Сохранённые настройки отсутствуют."),
                _ => UiText.Get("Эффекты уже отключены.")
            };
            SetStatus(WindowEffectsStatus, message);
            return (message, false);
        }
        catch (Exception ex) when (IsSystemError(ex))
        {
            SetStatus(WindowEffectsStatus, ex.Message, error: true);
            return (ex.Message, true);
        }
        finally
        {
            if (!closing)
                await ReadWindowEffectsAsync();
            workingWithWindowEffects = false;
        }
    }
}
