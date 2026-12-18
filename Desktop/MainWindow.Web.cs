using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SmartResourceDispatcher.Core;

namespace CoreShift.Desktop;

public partial class MainWindow
{
    private const string WebOrigin = "https://coreshift.invalid";
    private const string WebEntry = WebOrigin + "/index.html";
    private static readonly TimeSpan WebIdleReleaseDelay = TimeSpan.FromSeconds(8);
    private const int WebCleanWindowSize = 40;
    [Flags]
    private enum WebParts
    {
        None = 0, Body = 1, Overview = 2, Chrome = 4, Banner = 8, Settings = 16, Confirmation = 32,
        All = Body | Overview | Chrome | Banner | Settings | Confirmation
    }
    private static readonly string[] WebPaletteKeys = ["Canvas", "Panel", "Raised", "Line", "Text", "Muted", "Accent",
        "AccentText", "Selected", "Hover", "Warning", "Violet", "BoardSurface", "Standby"];
    private static readonly string[] WebLabelKeys =
    [
        "Обзор системы", "Настройки", "Шифтер", "Поиск разделов и действий", "Поисковый запрос", "Совпадений нет",
        "Свернуть", "Развернуть", "Закрыть", "Оперативная память", "Загрузка процессора", "Свободно на диске Windows",
        "Процессор", "Видеокарта", "Память", "Накопитель", "Подробнее", "Обновить", "До и после",
        "Что тормозит ПК?", "Мои изменения", "Схема компьютера", "Открыть 3D", "Вернуться к 2D", "Сбросить вид", "Последняя минута", "Нагрузка и ресурсы",
        "Перетащите для поворота, прокрутите для масштаба.", "Выберите компонент, чтобы увидеть показания."
    ];
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault
    };

    private WebView2? webView;
    private WebControlProjection? webProjection;
    private SettingsWindow? webSettings;
    private DispatcherTimer? webReleaseTimer;
    private WebChromeData? webChromeData;
    private WebParts pendingWebParts;
    private DispatcherOperation? pendingWebUpdate;
    private readonly Dictionary<string, JsonElement> lastWebSections = new(StringComparer.Ordinal);
    private int lastWebPage = -1;
    private int webCleanStart;
    private int webCleanRevision;
    private bool preparingWeb;
    private bool webReady;
    private bool webFailed;
    private bool webRequested;
    private string? webScrollTarget;
    private DispatcherFrame? webConfirmationFrame;
    private WebConfirmation? webConfirmation;
    private bool webConfirmed;
    private int webConfirmationId;
    private SearchAction[] webSearchActions = [];

    private sealed record WebRequest(string? Op, string? Id, JsonElement Value);
    private sealed record WebDisplay(string Id, string Title, string Group);
    private sealed record WebSearchResult(string Title, string Description, string Category, string Keywords);
    private sealed record WebChromeData(Dictionary<string, string> Palette, Dictionary<string, string> Labels,
        WebDisplay[] Navigation, WebSearchResult[] Search);
    private sealed record WebConfirmation(int Id, string Title, string Message, string Action, string Cancel);

    internal void EnableWebInterface()
    {
        webRequested = true;
        Loaded += (_, _) => PrepareWebWhenVisible();
        IsVisibleChanged += (_, _) => SyncWebVisibility();
        StateChanged += (_, _) => SyncWebVisibility();
        Activated += (_, _) => SyncWebMemoryTarget();
        Deactivated += (_, _) => SyncWebMemoryTarget();
    }

    private bool WebForeground => IsLoaded && IsVisible && WindowState != WindowState.Minimized && !closing;

    private void SyncWebVisibility()
    {
        if (!WebForeground)
        {
            CompleteWebConfirmation(false);
            SyncWebMemoryTarget();
            if (webReady && !closing)
            {
                if (webReleaseTimer is null)
                {
                    webReleaseTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = WebIdleReleaseDelay };
                    webReleaseTimer.Tick += (_, _) =>
                    {
                        webReleaseTimer.Stop();
                        if (!WebForeground && !closing)
                            RestoreNativeSurface();
                    };
                }
                webReleaseTimer.Start();
            }
            return;
        }
        webReleaseTimer?.Stop();
        PrepareWebWhenVisible();
        if (webReady)
        {
            SyncWebMemoryTarget();
            SendWebState(WebParts.All);
        }
    }

    private void SyncWebMemoryTarget()
    {
        if (!webReady || webView?.CoreWebView2 is not { } core)
            return;
        try
        {
            var level = WebForeground && IsActive ? CoreWebView2MemoryUsageTargetLevel.Normal : CoreWebView2MemoryUsageTargetLevel.Low;
            if (core.MemoryUsageTargetLevel != level)
                core.MemoryUsageTargetLevel = level;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or NotImplementedException)
        {
            Debug.WriteLine(ex.Message);
        }
    }

    private async void PrepareWebWhenVisible()
    {
        if (!webRequested || !WebForeground || preparingWeb || webReady || webFailed)
            return;
        preparingWeb = true;
        try
        {
            // This uses the installed Edge runtime with a profile dedicated to this frontend.
            string profile = Path.Combine(localState.DirectoryPath, "WebView2");
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profile);
            if (closing)
                return;
            var view = new WebView2
            {
                DefaultBackgroundColor = lightTheme ? System.Drawing.Color.White : System.Drawing.Color.FromArgb(15, 20, 23)
            };
            webView = view;
            WebHost.Child = view;
            WebHost.Visibility = Visibility.Visible;
            await view.EnsureCoreWebView2Async(environment);
            if (closing || !ReferenceEquals(webView, view))
                return;
            var core = view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsBuiltInErrorPageEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.FrameNavigationStarting += (_, e) => e.Cancel = true;
            core.NavigationStarting += (_, e) => e.Cancel = e.Uri != WebEntry;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += ServeWebAsset;
            core.WebMessageReceived += ReceiveWebMessage;
            core.ProcessFailed += WebProcessFailed;
            core.NavigationCompleted += WebNavigationCompleted;
            webProjection = new WebControlProjection(this, ProjectLiveItems);
            core.Navigate(WebEntry);
            await Task.Delay(TimeSpan.FromSeconds(6));
            if (!webReady && !closing && ReferenceEquals(webView, view))
                FallBackToNative();
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or IOException or
            InvalidOperationException or UnauthorizedAccessException or DllNotFoundException or BadImageFormatException)
        {
            Debug.WriteLine(ex);
            FallBackToNative();
        }
        finally { preparingWeb = false; }
    }

    private void WebProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
            _ = Dispatcher.BeginInvoke(() => { if (webView is { } view && ReferenceEquals(view.CoreWebView2, sender)) FallBackToNative(); });
    }

    private void WebNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!e.IsSuccess)
            _ = Dispatcher.BeginInvoke(() => { if (webView is { } view && ReferenceEquals(view.CoreWebView2, sender)) FallBackToNative(); });
    }

    private void ServeWebAsset(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var environment = webView?.CoreWebView2?.Environment;
        if (environment is null)
            return;
        var (file, mime) = e.Request.Uri switch
        {
            WebEntry => ("index.html", "text/html; charset=utf-8"),
            WebOrigin + "/style.css" => ("style.css", "text/css; charset=utf-8"),
            WebOrigin + "/app.js" => ("app.js", "text/javascript; charset=utf-8"),
            WebOrigin + "/board.js" => ("board.js", "text/javascript; charset=utf-8"),
            WebOrigin + "/controls.js" => ("controls.js", "text/javascript; charset=utf-8"),
            WebOrigin + "/dom.js" => ("dom.js", "text/javascript; charset=utf-8"),
            WebOrigin + "/overview.js" => ("overview.js", "text/javascript; charset=utf-8"),
            _ => (null, null)
        };
        if (file is null || e.Request.Method != "GET" ||
            typeof(MainWindow).Assembly.GetManifestResourceStream("CoreShift.Web." + file) is not { } source)
        {
            e.Response = environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
            return;
        }
        using (source)
        {
            var body = new MemoryStream();
            source.CopyTo(body);
            body.Position = 0;
            const string csp = "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; form-action 'none'; frame-ancestors 'none'; base-uri 'none'";
            e.Response = environment.CreateWebResourceResponse(body, 200, "OK",
                $"Content-Type: {mime}\r\nContent-Security-Policy: {csp}\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store");
        }
    }

    private void ReceiveWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (e.Source != WebEntry || closing || e.WebMessageAsJson.Length > 8192)
            return;
        try
        {
            var request = JsonSerializer.Deserialize<WebRequest>(e.WebMessageAsJson, WebJson);
            if (request?.Op is { } operation)
                _ = Dispatcher.BeginInvoke(() => DispatchWebRequest(operation, request), DispatcherPriority.Input);
        }
        catch (JsonException ex) { Debug.WriteLine(ex.Message); }
    }

    private void DispatchWebRequest(string operation, WebRequest request)
    {
        if (closing || webView is null || webFailed)
            return;
        if (!webReady)
        {
            if (operation != "ready")
                return;
            webReady = true;
            WindowSurface.Opacity = 0;
            WindowSurface.IsHitTestVisible = false;
            KeyboardNavigation.SetTabNavigation(WindowSurface, KeyboardNavigationMode.None);
            WindowChrome.GetWindowChrome(this)?.SetCurrentValue(WindowChrome.CaptionHeightProperty, 0d);
            ReleaseBoardView();
            SyncWebVisibility();
            webView.Focus();
            return;
        }

        if (webConfirmation is { } confirmation)
        {
            if (operation == "confirm" && request.Id == confirmation.Id.ToString(CultureInfo.InvariantCulture) &&
                request.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                CompleteWebConfirmation(request.Value.GetBoolean());
            return;
        }

        try
        {
            switch (operation)
            {
                case "navigate" when TryWebIndex(request.Value, SectionButtons.Length, out int page):
                    webSettings = null;
                    SectionButtons[page].IsChecked = true;
                    break;
                case "control" when request.Id is { Length: <= 196 } id:
                    webProjection?.Invoke(id, request.Value);
                    break;
                case "cleanWindow" when CleanNav.IsChecked == true && lastScan is { } scan &&
                    request.Id == webCleanRevision.ToString(CultureInfo.InvariantCulture) &&
                    TryWebIndex(request.Value, scan.Files.Count, out int start):
                    if (webCleanStart != start)
                    {
                        webCleanStart = start;
                        SendWebState();
                    }
                    return;
                case "cleanInclude" when CleanNav.IsChecked == true && lastScan is { } clean &&
                    CleanCategoryChoices.IsEnabled && request.Id?.StartsWith($"{webCleanRevision}:", StringComparison.Ordinal) == true &&
                    int.TryParse(request.Id.AsSpan(request.Id.IndexOf(':') + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int index) &&
                    (uint)index < (uint)clean.Files.Count && request.Value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                    clean.Files[index].Included = request.Value.GetBoolean();
                    SendWebState();
                    return;
                case "settings":
                    webSettings ??= new SettingsWindow(this, preferences, projected: true);
                    break;
                case "assistant":
                    OpenAssistant();
                    break;
                case "settingsClose":
                    webSettings = null;
                    break;
                case "settingsSection" when webSettings is { } settings &&
                    TryWebIndex(request.Value, settings.WebSectionNames.Length, out int section):
                    settings.SelectWebSection(section);
                    break;
                case "search" when TryWebIndex(request.Value, webSearchActions.Length, out int result):
                    webSettings = null;
                    webSearchActions[result].Execute();
                    break;
                case "refresh" when OverviewNav.IsChecked == true && RefreshComponentsButton.IsEnabled:
                    RefreshComponentsClick(RefreshComponentsButton, new RoutedEventArgs());
                    break;
                case "mark" when OverviewNav.IsChecked == true:
                    MarkClick(this, new RoutedEventArgs());
                    break;
                case "advice" when OverviewNav.IsChecked == true:
                    AdviceClick(this, new RoutedEventArgs());
                    break;
                case "quickDiagnosis" when OverviewNav.IsChecked == true:
                    OpenQuickDiagnosisClick(this, new RoutedEventArgs());
                    break;
                case "myChanges" when OverviewNav.IsChecked == true:
                    OpenMyChangesClick(this, new RoutedEventArgs());
                    break;
                case "part" when OverviewNav.IsChecked == true && TryWebIndex(request.Value, 4, out int part):
                    SelectBoardPart((BoardPart)part);
                    break;
                case "boardDrive" when OverviewNav.IsChecked == true && componentInventory is { } inventory &&
                    TryWebIndex(request.Value, inventory.Drives.Length, out int drive):
                    SelectBoardDrive(inventory.Drives[drive]);
                    break;
                case "partDetails" when OverviewNav.IsChecked == true:
                    OpenBoardDetailsClick(this, new RoutedEventArgs());
                    break;
                case "minimize":
                    WindowState = WindowState.Minimized;
                    break;
                case "maximize":
                    MaximizeClick(this, new RoutedEventArgs());
                    break;
                case "drag" when Mouse.LeftButton == MouseButtonState.Pressed && WindowState == WindowState.Normal:
                    DragMove();
                    break;
                case "close":
                    Close();
                    break;
            }
        }
        catch (Exception ex) when (IsSystemError(ex))
        {
            Debug.WriteLine(ex);
        }
        SendWebState(operation switch
        {
            "navigate" or "search" => WebParts.Body | WebParts.Settings,
            "settings" or "settingsClose" or "settingsSection" => WebParts.Settings,
            "control" when request.Id?.StartsWith("settings", StringComparison.Ordinal) == true => WebParts.Settings,
            "control" when request.Id?.StartsWith("update.", StringComparison.Ordinal) == true => WebParts.Banner,
            "control" => WebParts.Body,
            "refresh" or "part" or "boardDrive" or "partDetails" => WebParts.Overview,
            _ => WebParts.None
        });
    }

    private void SendWebState(WebParts parts = WebParts.Body)
    {
        if (!webReady || parts == WebParts.None)
            return;
        pendingWebParts |= parts;
        if (WebForeground && pendingWebUpdate is null)
        {
            pendingWebUpdate = Dispatcher.BeginInvoke(() =>
            {
                pendingWebUpdate = null;
                FlushWebState();
            }, DispatcherPriority.Background);
        }
    }

    internal void RefreshWebSettings() => SendWebState(WebParts.Settings);

    private void FlushWebState()
    {
        if (webProjection is not { } projection || webView?.CoreWebView2 is not { } core || !webReady || !WebForeground)
            return;
        int page = Math.Max(0, Array.FindIndex(SectionButtons, button => button.IsChecked == true));
        WebParts parts = pendingWebParts;
        pendingWebParts = WebParts.None;
        var delta = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        void Include(string section, object? value)
        {
            var json = JsonSerializer.SerializeToElement(value, WebJson);
            if (!lastWebSections.TryGetValue(section, out var previous) || !JsonElement.DeepEquals(previous, json))
                delta.Add(section, json);
        }

        if (page != lastWebPage)
        {
            Include("page", page);
            parts |= WebParts.Body | WebParts.Overview;
        }
        if ((parts & WebParts.Chrome) != 0)
        {
            var chrome = webChromeData ??= ReadWebChrome();
            Include("chrome", new
            {
                chrome.Palette, chrome.Labels, chrome.Navigation, chrome.Search,
                english = UiText.IsEnglish, light = lightTheme, density = (int)preferences.Density,
                background = (int)preferences.Background, glass = !SystemParameters.HighContrast,
                animation = UiMotion.CanAnimate(WindowSurface), hover = preferences.HoverEffects && UiMotion.CanAnimate(WindowSurface),
                artwork = preferences.ShowHardwareArtwork, initial3D = preferences.OpenBoardIn3D
            });
        }
        if ((parts & WebParts.Body) != 0)
        {
            FrameworkElement[] panels = [OverviewPage, PcInfoPage, MemoryPage, CleanPage, TweaksPage, PrivacyPage,
                ProfilePage, SnapshotsPage, PackagesPage, PersonalizationPage];
            projection.Begin();
            Include("body", page switch
            {
                0 => projection.Project("overview", OverviewDetails),
                1 => ProjectPcInfo(projection),
                _ => projection.Project($"page{page}", panels[page])
            });
        }
        if ((parts & WebParts.Banner) != 0)
        {
            projection.Begin("banner");
            Include("banner", projection.Project("update", UpdateBanner));
        }
        if ((parts & WebParts.Settings) != 0)
        {
            projection.Begin("settings");
            Include("settings", webSettings is not { } settings ? null : new
            {
                sections = settings.WebSectionNames, index = settings.WebSectionIndex,
                body = projection.Project($"settings{settings.WebSectionIndex}", settings.WebSection, settings.WebStatus)
            });
        }
        if ((parts & WebParts.Confirmation) != 0)
            Include("confirmation", webConfirmation);
        if ((parts & WebParts.Overview) != 0 && page == 0)
        {
            Include("overview", new
            {
                host = HostNameText.Text, windows = ComponentWindows.Text, refresh = RefreshStatus.Text, interval = preferences.OverviewInterval,
                warning = lastOverview?.HasErrors == true,
                cpu = CpuLoadText.Text, ram = RamPercent.Text, ramDetail = RamUsage.Text,
                disk = SystemDiskFreeText.Text, diskDetail = SystemDiskVolumeText.Text, diskFill = SystemDiskMeter.Value,
                adviceTitle = AdviceTitle.Text, adviceReason = AdviceReason.Text, action = AdviceAction.Content,
                markLabel = MarkButton.Content, markEnabled = MarkButton.IsEnabled, markText = mark is null ? "" : MarkStatus.Text,
                markAge = mark is null ? (long?)null : timeline.Now - mark.Tick,
                points = timeline.Samples.Select(p => new { age = timeline.Now - p.Time,
                    cpu = p.Cpu is double c ? Math.Round(c, 1) : (double?)null, ram = p.Ram is double m ? Math.Round(m, 1) : (double?)null }),
                part = (int)boardSelection, partTitle = BoardSelectionLabel.Text, partName = BoardSelectionName.Text,
                drives = componentInventory?.Drives,
                driveIndex = componentInventory is { } hardware ? Math.Max(0, Array.FindIndex(hardware.Drives, item => item.Number == CurrentBoardDrive?.Number)) : 0,
                partValue = BoardSelectionReading.Text, partDetail = BoardSelectionDetail.Text,
                components = new[] { componentInventory?.Cpu, dashboardGraphics?.Name, RamPercent.Text, SystemDiskFreeText.Text },
                focus = OverviewFocusButton.Content?.ToString()
            });
        }
        if (webScrollTarget is { } target)
            delta["scrollTarget"] = JsonSerializer.SerializeToElement(target, WebJson);
        if (delta.Count == 0)
            return;
        try
        {
            core.PostWebMessageAsJson(JsonSerializer.Serialize(delta, WebJson));
            foreach (var (section, value) in delta)
                if (section != "scrollTarget")
                    lastWebSections[section] = value;
            lastWebPage = page;
            webScrollTarget = null;
        }
        catch (InvalidOperationException ex) { Debug.WriteLine(ex); }
    }

    private WebChromeData ReadWebChrome()
    {
        var palette = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string key in WebPaletteKeys)
        {
            if (TryFindResource(key) is SolidColorBrush brush)
                palette[key.ToLowerInvariant()] = $"#{brush.Color.R:x2}{brush.Color.G:x2}{brush.Color.B:x2}";
        }

        var navigation = SectionButtons.Select((button, index) => new WebDisplay(index.ToString(CultureInfo.InvariantCulture),
            button.Content?.ToString() ?? "", index switch { 0 or 1 or 2 => UiText.Get("Система"),
                6 or 7 => UiText.Get("Сеансы"), _ => UiText.Get("Обслуживание") })).ToArray();
        webSearchActions = SearchActions();
        var search = webSearchActions.Select(action => new WebSearchResult(action.Title, action.Description, action.Category, action.Keywords)).ToArray();
        return new WebChromeData(palette, WebLabelKeys.ToDictionary(key => key, UiText.Get, StringComparer.Ordinal), navigation, search);
    }

    private WebNode? ProjectLiveItems(string id, ItemsControl list, bool enabled, Action<string, Action> register)
    {
        if (ReferenceEquals(list, CleanItems) && lastScan is { } scan)
        {
            int start = Math.Clamp(webCleanStart, 0, Math.Max(0, scan.Files.Count - WebCleanWindowSize));
            int length = Math.Min(WebCleanWindowSize, scan.Files.Count - start);
            var cleanRows = new WebNode[length];
            for (int offset = 0; offset < length; offset++)
            {
                int index = start + offset;
                var row = scan.Files[index];
                cleanRows[offset] = new WebNode($"{webCleanRevision}:{index}", "clean-file", Text: row.Path,
                    Label: row.Size, Checked: row.Included, Disabled: !enabled || !CleanCategoryChoices.IsEnabled);
            }
            return new WebNode(id, "clean-files", Index: start, Value: webCleanRevision, Maximum: scan.Files.Count, Children: cleanRows);
        }
        if (ReferenceEquals(list, MemoryProcesses))
            return ProjectMemoryProcesses(id, enabled, register);
        if (list.ItemsSource is not TweakRow[] policies)
            return null;

        var rows = policies.Select(policy =>
        {
            string key = $"{id}.{policy.Tweak.Id}";
            WebNode Command(string suffix, string title, bool available, Action action, string? style = null)
            {
                string command = $"{key}.{suffix}";
                if (enabled && available)
                    register(command, action);
                return new WebNode(command, "button", Text: UiText.Get(title), Style: style, Disabled: !enabled || !available);
            }

            var actions = new List<WebNode>(3)
            {
                Command("apply", "Применить", policy.CanApply, () => _ = ChangeTweakAsync(policy, restore: false), "primary"),
                Command("restore", "Восстановить", policy.CanRestore, () => _ = ChangeTweakAsync(policy, restore: true))
            };
            if (policy.SettingsUri is { } uri)
                actions.Add(Command("settings", "Параметры пользователя", true, () => OpenTweakSettings(uri)));

            return new WebNode(key, "item", Children: [new WebNode($"{key}.card", "card", Children:
            [
                new($"{key}.title", "text", Text: policy.Name, Style: "heading"),
                new($"{key}.state", "text", Text: policy.State, Style: "policy-state"),
                new($"{key}.description", "text", Text: policy.Description, Style: "muted"),
                new($"{key}.risk", "text", Text: policy.Risk, Style: "muted"),
                new($"{key}.actions", "row", Children: actions.ToArray())
            ])]);
        }).ToArray();
        return new WebNode(id, "items", Children: rows);
    }

    private static bool TryWebIndex(JsonElement value, int count, out int index)
    {
        index = -1;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out index) && index >= 0 && index < count;
    }

    internal bool Confirm(string title, string message, string action)
    {
        if (!webReady || !WebForeground)
            return new ConfirmDialog(title, message, action) { Owner = this }.ShowDialog() == true;
        if (webConfirmationFrame is not null)
            return false;

        // The existing operations expect a synchronous choice. Web messages are dispatched outside the COM callback.
        var frame = new DispatcherFrame();
        webConfirmationFrame = frame;
        webConfirmation = new(++webConfirmationId, title, message, action, UiText.Get("Отмена"));
        webConfirmed = false;
        try
        {
            pendingWebParts |= WebParts.Confirmation;
            FlushWebState();
            Dispatcher.PushFrame(frame);
            return webConfirmed && !closing;
        }
        finally
        {
            webConfirmation = null;
            webConfirmationFrame = null;
            SendWebState(WebParts.Confirmation);
        }
    }

    private void CompleteWebConfirmation(bool confirmed)
    {
        if (webConfirmationFrame is not { } frame)
            return;
        webConfirmed = confirmed;
        frame.Continue = false;
    }

    private void FallBackToNative()
    {
        if (closing || webFailed)
            return;
        webFailed = true;
        RestoreNativeSurface();
    }

    private void RestoreNativeSurface()
    {
        DisposeWebInterface();
        WebHost.Visibility = Visibility.Collapsed;
        WindowSurface.Opacity = 1;
        WindowSurface.IsHitTestVisible = true;
        KeyboardNavigation.SetTabNavigation(WindowSurface, KeyboardNavigationMode.Continue);
        WindowChrome.GetWindowChrome(this)?.SetCurrentValue(WindowChrome.CaptionHeightProperty, 64d);
        UpdateBoardView();
    }

    private void DisposeWebInterface()
    {
        CompleteWebConfirmation(false);
        webReleaseTimer?.Stop();
        pendingWebUpdate?.Abort();
        pendingWebUpdate = null;
        pendingWebParts = WebParts.None;
        webProjection = null;
        webSettings = null;
        webChromeData = null;
        webSearchActions = [];
        webReady = false;
        lastWebPage = -1;
        lastWebSections.Clear();
        var view = webView;
        if (view?.CoreWebView2 is { } core)
        {
            core.WebResourceRequested -= ServeWebAsset;
            core.WebMessageReceived -= ReceiveWebMessage;
            core.NavigationCompleted -= WebNavigationCompleted;
            core.ProcessFailed -= WebProcessFailed;
        }
        webView = null;
        WebHost.Child = null;
        view?.Dispose();
    }
}
