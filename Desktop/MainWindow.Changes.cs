using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using SmartResourceDispatcher.Core;

namespace CoreShift.Desktop;

public partial class MainWindow
{
    private sealed record SavedChange(string Name, string Detail, string ActionLabel, Action? Open,
        Func<Window, Task<(string Message, bool Error)?>>? Restore = null);
    private bool askedAboutInterruptedPowerPlan;
    private bool workingWithChanges;

    private async void OfferInterruptedPowerPlanRecovery()
    {
        if (askedAboutInterruptedPowerPlan || closing || !IsVisible || WindowState == WindowState.Minimized)
            return;
        askedAboutInterruptedPowerPlan = true;
        try
        {
            var recovery = await RunInBackground(GamePowerProfile.ReadInterruptedPlan);
            if (!closing && IsVisible && WindowState != WindowState.Minimized && recovery is not null)
                await ConfirmPowerRecoveryAsync(recovery);
            else if (!closing && recovery is not null)
                askedAboutInterruptedPowerPlan = false;
        }
        catch (Exception ex) when (GamePowerProfile.IsRecoveryError(ex))
        {
            ShowPowerRecoveryStatus(ex.Message, error: true);
        }
    }

    private async Task ConfirmPowerRecoveryAsync(GamePowerProfile.RecoveryPlan recovery)
    {
        string title = UiText.Get("Восстановить план питания?");
        var dialog = new ConfirmDialog(title,
            string.Format(CultureInfo.CurrentCulture,
                UiText.Get("После прерванного сеанса всё ещё включён план «Высокая производительность». Вернуть прежний план «{0}»?"),
                recovery.Name), UiText.Get("Восстановить")) { Owner = this };
        if (dialog.ShowDialog() != true || closing)
            return;

        try
        {
            bool restored = await TrackOperation(RestorePowerWithPrivilegesAsync(recovery.Original));
            ShowPowerRecoveryStatus(UiText.Get(restored ? "Восстановлен исходный план питания."
                : "Восстановление плана не требуется или им уже управляет работающий профиль."), !restored);
        }
        catch (Exception ex) when (GamePowerProfile.IsRecoveryError(ex) || ex is InvalidOperationException)
        {
            ShowPowerRecoveryStatus(UiText.Format($"Не удалось восстановить план питания: {ex.Message}"), true);
        }
    }

    private void ShowPowerRecoveryStatus(string text, bool error)
    {
        if (closing)
            return;
        SetStatus(ProfilePowerStatus, text, error);
        if (IsVisible)
            MessageBox.Show(this, text, UiText.Get("План питания"),
                MessageBoxButton.OK, error ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    private void OpenMyChangesClick(object sender, RoutedEventArgs e) => OpenMyChanges();

    private async void OpenMyChanges()
    {
        if (workingWithChanges || closing)
            return;
        workingWithChanges = true;
        try
        {
            List<SavedChange> changes = await RunInBackground(ReadMyChanges);
            if (closing)
                return;

            string title = UiText.Get("Мои изменения");
            var dialog = new Window
            {
                Title = title, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false, Width = 650, Height = 530, MinWidth = 390, MinHeight = 300,
                FontFamily = FontFamily, FontSize = FontSize
            };
            dialog.SetResourceReference(BackgroundProperty, "Panel");
            dialog.SetResourceReference(ForegroundProperty, "Text");

            var shell = new DockPanel { Margin = new Thickness(22), LastChildFill = true };
            dialog.Content = shell;
            var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            heading.Children.Add(new TextBlock { Text = title, FontSize = 24, FontWeight = FontWeights.SemiBold });
            heading.Children.Add(ChangeText(UiText.Get("Здесь показаны изменения с сохранённым исходным значением. Удаление файлов и приложений нельзя отменить отсюда.")));
            DockPanel.SetDock(heading, Dock.Top);
            shell.Children.Add(heading);

            var closeButton = new Button { Content = UiText.Get("Закрыть"), IsCancel = true,
                HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            DockPanel.SetDock(closeButton, Dock.Bottom);
            shell.Children.Add(closeButton);
            var status = ChangeText("");
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            DockPanel.SetDock(status, Dock.Bottom);
            shell.Children.Add(status);
            var list = new StackPanel();
            shell.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list });
            Action? open = null;

            void ShowChanges(List<SavedChange> items)
            {
                list.Children.Clear();
                if (items.Count == 0)
                    list.Children.Add(ChangeText(UiText.Get("Нет изменений с сохранённой копией.")));
                foreach (var item in items)
                {
                    var content = new StackPanel();
                    content.Children.Add(new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                    if (item.Detail.Length > 0)
                        content.Children.Add(ChangeText(item.Detail));
                    if (item.Open is not null || item.Restore is not null)
                    {
                        var button = new Button { Content = item.ActionLabel, Margin = new Thickness(0, 8, 0, 0),
                            HorizontalAlignment = HorizontalAlignment.Left };
                        button.Click += async (_, _) =>
                        {
                            if (item.Restore is not { } restore)
                            {
                                open = item.Open;
                                dialog.Close();
                                return;
                            }

                            try
                            {
                                list.IsEnabled = false;
                                var outcome = await restore(dialog);
                                if (outcome is not { } result || !dialog.IsLoaded || closing)
                                    return;
                                SetStatus(status, result.Message, result.Error);
                                var updated = await RunInBackground(ReadMyChanges);
                                if (dialog.IsLoaded && !closing)
                                    ShowChanges(updated);
                            }
                            catch (Exception ex) when (IsSystemError(ex))
                            {
                                if (dialog.IsLoaded && !closing)
                                    SetStatus(status, ex.Message, error: true);
                            }
                            finally { list.IsEnabled = true; }
                        };
                        content.Children.Add(button);
                    }
                    var tile = new Border { Child = content, Padding = new Thickness(12), Margin = new Thickness(0, 0, 8, 8),
                        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8) };
                    tile.SetResourceReference(Border.BorderBrushProperty, "Line");
                    list.Children.Add(tile);
                }
            }

            ShowChanges(changes);
            dialog.ShowDialog();
            if (!closing)
                open?.Invoke();
        }
        catch (Exception ex) when (IsSystemError(ex) || AppPreferences.IsFileError(ex) || ex is FormatException or OverflowException or KeyNotFoundException)
        {
            if (!closing)
                MessageBox.Show(this, ex.Message, UiText.Get("Мои изменения"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { workingWithChanges = false; }
    }

    private async Task<(string Message, bool Error)?> ConfirmWindowEffectsRestoreAsync(Window owner)
    {
        var confirm = new ConfirmDialog(UiText.Get("Восстановить визуальные эффекты?"),
            UiText.Get("CoreShift вернёт сохранённые значения для визуальных эффектов, которые он отключил."),
            UiText.Get("Восстановить")) { Owner = owner };
        if (confirm.ShowDialog() != true || closing)
            return null;

        return await ChangeWindowEffectsAsync(restore: true);
    }

    private static TextBlock ChangeText(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return block;
    }

    private List<SavedChange> ReadMyChanges()
    {
        var changes = new List<SavedChange>();
        RegistryView view = Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Default;
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
        using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, view);
        using var machineBackups = machine.OpenSubKey(TweaksEngine.BackupPath);
        using var userBackups = user.OpenSubKey(TweaksEngine.BackupPath);
        string section = UiText.Get("Открыть настройки");
        string unavailable = UiText.Get("Не удалось прочитать исходное значение.");

        void Route(RadioButton nav, FrameworkElement target, TabControl? tabs = null, int tab = 0)
        {
            nav.IsChecked = true;
            if (tabs is not null)
                tabs.SelectedIndex = tab;
            BringControlIntoView(target);
            SendWebState();
        }

        void Inspect(string name, Action action)
        {
            try { action(); }
            catch (Exception ex) when (IsSystemError(ex) || AppPreferences.IsFileError(ex) ||
                ex is JsonException or FormatException or OverflowException or KeyNotFoundException)
            {
                changes.Add(new(UiText.Get(name), unavailable + " " + ex.Message, "", null));
            }
        }

        string Values(string original, string current) => string.Format(CultureInfo.CurrentCulture,
            UiText.Get("До: {0}\nСейчас: {1}"), original, current);
        string RegValue(int? value) => value?.ToString(CultureInfo.CurrentCulture)
            ?? UiText.Get("Не задано");

        void AddTweak(WindowsTweak tweak, Action route, int? on = null)
        {
            Inspect(tweak.Name, () =>
            {
                var backups = tweak.Hive == RegistryHive.LocalMachine ? machineBackups : userBackups;
                if (TweaksEngine.ReadBackup(backups, tweak) is not { } saved)
                    return;
                int? displayed = TweaksEngine.ReadSetting(tweak).Current;
                string Format(int? value) =>
                    on.HasValue && value == on ? UiText.Get("Включено")
                    : on.HasValue && value == 1 - on ? UiText.Get("Отключено") : RegValue(value);
                changes.Add(new(UiText.Get(tweak.Name), Values(Format(saved.Original), Format(displayed)), section, route));
            });
        }

        void AddTweaks(IEnumerable<WindowsTweak> catalog, Action route)
        {
            foreach (var tweak in catalog)
                AddTweak(tweak, route);
        }

        AddTweak(TweaksEngine.BackgroundDownloadLimit, () => Route(TweaksNav, RestoreDownloadLimitButton));
        AddTweaks(TweaksEngine.PerformanceCatalog, () => Route(TweaksNav, TweakItems));
        AddTweak(TweaksEngine.DiagnosticData, () => Route(PrivacyNav, DiagnosticRestoreButton));
        AddTweaks(TweaksEngine.DiagnosticPrivacyCatalog, () => Route(PrivacyNav, DiagnosticPrivacyItems, PrivacyPolicyTabs, 0));
        AddTweaks(TweaksEngine.RecommendationPrivacyCatalog, () => Route(PrivacyNav, RecommendationPrivacyItems, PrivacyPolicyTabs, 1));
        AddTweaks(TweaksEngine.CloudPrivacyCatalog, () => Route(PrivacyNav, CloudPrivacyItems, PrivacyPolicyTabs, 2));
        AddTweaks(TweaksEngine.AppPrivacyCatalog, () => Route(PrivacyNav, AppPrivacyItems, PrivacyPolicyTabs, 3));
        foreach (var choice in ProtectionChoices)
            AddTweak(choice.Tweak, () => Route(PrivacyNav, WindowsProtectionItems, PrivacyPolicyTabs, 4), choice.OnValue);

        AddTweaks(TweaksEngine.PersonalizationCatalog, () => Route(PersonalizationNav, PersonalizationItems, PersonalizationTabs, 0));
        AddTweaks(TweaksEngine.ExplorerCatalog, () => Route(PersonalizationNav, ExplorerPersonalizationItems, PersonalizationTabs, 1));
        AddTweaks(TweaksEngine.TaskbarCatalog, () => Route(PersonalizationNav, TaskbarPersonalizationItems, PersonalizationTabs, 2));
        foreach (var choice in AppearanceChoices)
            AddTweak(choice.Tweak, () => Route(PersonalizationNav, WindowsAppearanceItems, PersonalizationTabs, 0), choice.OnValue);
        foreach (var choice in TaskbarChoices)
            AddTweak(choice.Tweak, () => Route(PersonalizationNav, WindowsTaskbarItems, PersonalizationTabs, 2), choice.OnValue);

        Inspect("Файл подкачки", () =>
        {
            if (!PagefileIncrease.TryReadBackup(machineBackups, out var original))
                return;
            using var settings = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management");
            string[]? current = settings?.GetValue("PagingFiles") as string[];
            string Format(string[]? entries) => entries is { Length: > 0 }
                ? string.Join(", ", entries.Select(FormatPagefileEntry)) : UiText.Get("Не задано");
            changes.Add(new(UiText.Get("Файл подкачки"), Values(Format(original), Format(current)),
                section, () => Route(TweaksNav, RestorePagefileButton)));
        });
        Inspect("Визуальные эффекты", () =>
        {
            if (userBackups?.GetValue("window-effects") is not string saved)
                return;
            using var backup = JsonDocument.Parse(saved);
            var fields = new[] { "ClientArea", "MinimizeAndRestore", "Menus", "Tooltips" };
            int animations = fields.Count(field => backup.RootElement.GetProperty(field).GetBoolean());
            var state = WindowEffects.Read();
            changes.Add(new(UiText.Get("Визуальные эффекты"), Values(
                string.Format(CultureInfo.CurrentCulture, UiText.Get("Включено групп анимации: {0} из 4"), animations),
                UiText.Get(state.Optimized ? "Эффекты отключены" : "Эффекты настроены в Windows")),
                UiText.Get("Восстановить"), null, ConfirmWindowEffectsRestoreAsync));
        });
        Inspect("Обои рабочего стола", () =>
        {
            if (localState.Read<WallpaperBackup>("wallpaper-original.json") is not { } backup)
                return;
            string Format(string path) => string.IsNullOrEmpty(path) ? UiText.Get("Не задано") : Path.GetFileName(path);
            changes.Add(new(UiText.Get("Обои рабочего стола"), Values(Format(backup.Original), Format(ReadWallpaper())),
                section, () => Route(PersonalizationNav, WallpaperRestoreButton)));
        });
        Inspect("Исключения индексации", () =>
        {
            foreach (var folder in SearchIndexExclusions.ReadSavedFolders())
                changes.Add(new(UiText.Get("Исключения индексации"), folder + "\n" + Values(
                    UiText.Get("Папка была в области индексации"), UiText.Get("CoreShift сохранил исключение")),
                    section, () => Route(TweaksNav, IndexExclusionsList)));
        });
        Inspect("План питания", () =>
        {
            if (GamePowerProfile.ReadInterruptedPlan() is { } recovery)
                changes.Add(new(UiText.Get("План питания"), Values(recovery.Name, UiText.Get("Высокая производительность")),
                    UiText.Get("Восстановить"), async () => await ConfirmPowerRecoveryAsync(recovery)));
        });
        return changes;
    }

    private static string FormatPagefileEntry(string entry)
    {
        int last = entry.LastIndexOf(' ');
        int previous = last > 0 ? entry.LastIndexOf(' ', last - 1) : -1;
        if (previous <= 0 || !uint.TryParse(entry.AsSpan(previous + 1, last - previous - 1), out var initial)
            || !uint.TryParse(entry.AsSpan(last + 1), out var maximum))
            return entry;
        return initial == 0 && maximum == 0
            ? $"{entry[..previous]} · {UiText.Get("Размер определяет Windows")}"
            : $"{entry[..previous]} · {initial:N0}–{maximum:N0} МБ";
    }
}
