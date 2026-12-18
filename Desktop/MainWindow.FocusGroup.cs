using System.Diagnostics;
using System.Windows;
using SmartResourceDispatcher.Core;

namespace CoreShift.Desktop;

public partial class MainWindow
{
    private const string FocusGroupFile = "focus-group.json";
    private bool hasFocusGroup;

    private static string? ReadApplicationKey(ContextProfileManager.SelectedProcess identity)
    {
        try
        {
            using var process = Process.GetProcessById(identity.Id);
            if (process.StartTime.ToUniversalTime() != identity.StartedUtc) return null;
            string? key = FocusSelection.Key(process.MainModule?.FileName);
            return process.HasExited ? null : key;
        }
        catch (Exception ex) when (IsSystemError(ex)) { return null; }
    }

    private string[] ReadFocusGroup()
    {
        try
        {
            return localState.Read<string[]>(FocusGroupFile, protect: true) ?? [];
        }
        catch (Exception ex) when (AppPreferences.IsFileError(ex))
        {
            SetStatus(GroupStatus, UiText.Get("Не удалось прочитать набор. Сохраните выбор заново."), true);
            return [];
        }
    }

    private async void RecallGroupClick(object sender, RoutedEventArgs e)
    {
        if (!RecallGroupButton.IsEnabled) return;
        string[] saved = ReadFocusGroup();
        if (saved.Length != 0) await RefreshProfileApplicationsAsync(saved);
    }

    private void ForgetGroupClick(object sender, RoutedEventArgs e)
    {
        if (ForgetGroupButton.IsEnabled) WriteFocusGroup([]);
    }

    private async void SaveGroupClick(object sender, RoutedEventArgs e)
    {
        if (!SaveGroupButton.IsEnabled) return;
        var selected = profileApplications.Where(row => row.IsSelected).Select(row => row.Process).ToArray();
        if (selected.Length == 0) return;
        loadingProfileApplications = true;
        UpdateProfileControls();
        try
        {
            var keys = await RunInBackground(() => selected.Select(ReadApplicationKey).OfType<string>().Distinct().ToArray());
            if (closing) return;
            if (keys.Length != selected.Length)
                SetStatus(GroupStatus, UiText.Get("Выберите по одному процессу каждого приложения с доступным путём к файлу."), true);
            else
                WriteFocusGroup(keys);
        }
        finally
        {
            loadingProfileApplications = false;
            UpdateProfileControls();
            SendWebState();
        }
    }

    private void WriteFocusGroup(string[] keys)
    {
        try
        {
            localState.Write(FocusGroupFile, keys, protect: true);
            hasFocusGroup = keys.Length != 0;
            SetStatus(GroupStatus, hasFocusGroup
                ? UiText.Format($"Сохранено приложений — {keys.Length}. Кнопка «Мой набор» найдёт их среди запущенных.")
                : UiText.Get("Набор удалён. Текущий выбор сохранён на экране."));
            UpdateProfileControls();
        }
        catch (Exception ex) when (AppPreferences.IsFileError(ex))
        {
            SetStatus(GroupStatus, UiText.Get("Не удалось сохранить набор приложений."), true);
        }
    }
}
