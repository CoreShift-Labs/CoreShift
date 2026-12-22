using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using SmartResourceDispatcher.Core;

namespace CoreShift.Desktop;

public partial class AssistantWindow : Window
{
    private readonly List<AssistantService.Turn> history = [];
    private readonly Func<CancellationToken, Task<string>> readSnapshot;
    private readonly Func<Task<float?>> readGpuTemperature;
    private readonly Func<Task<MemoryKnowledge.Configuration>> readMemory;
    private readonly CancellationTokenSource lifetime = new();
    private readonly TranscriptLineReveal lineReveal;
    private readonly string? apiKey;
    private readonly string? keyNotice;
    private CancellationTokenSource? activeAnswer;
    private AssistantImage? image;
    private bool busy;
    private bool readingImage;
    private bool attachDevice;
    private bool previousGpuOverclock;
    private bool closed;
    private int generation;

    internal AssistantWindow(Func<CancellationToken, Task<string>> readSnapshot, Func<Task<float?>> readGpuTemperature,
        Func<Task<MemoryKnowledge.Configuration>> readMemory)
    {
        this.readSnapshot = readSnapshot;
        this.readGpuTemperature = readGpuTemperature;
        this.readMemory = readMemory;
        try
        {
            apiKey = DeepSeekCredentials.Read(AppContext.BaseDirectory);
        }
        catch (FormatException)
        {
            keyNotice = UiText.Get("Проверьте формат API-ключа и перезапустите CoreShift.");
        }
        catch (Exception ex) when (AppPreferences.IsFileError(ex))
        {
            keyNotice = UiText.Get("Не удалось прочитать API-ключ.");
        }
        InitializeComponent();
        lineReveal = new TranscriptLineReveal(Transcript);
        UpdateControls();
        Closed += (_, _) =>
        {
            closed = true;
            lineReveal.Finish();
            lifetime.Cancel();
            lifetime.Dispose();
        };
        Loaded += (_, _) => Question.Focus();
    }

    private void UpdateControls(string? notice = null)
    {
        bool canAttach = apiKey is not null && !busy && !readingImage;
        SubmitButton.IsEnabled = !busy && !readingImage;
        CheckMemoryButton.IsEnabled = SubmitButton.IsEnabled && image is null;
        PhotoButton.IsEnabled = canAttach;
        AttachmentButton.IsEnabled = canAttach;
        Attachments.Visibility = apiKey is not null ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        AttachmentButton.Content = UiText.Get(attachDevice ? "Сводка ПК прикреплена · убрать" : "Прикрепить сведения о ПК");
        ImageAttachment.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
        ImagePreview.Source = image?.Preview;
        ImageName.Text = image?.Name ?? "";
        Status.Text = notice ?? (busy ? UiText.Get("Шифтер готовит ответ…")
            : readingImage ? UiText.Get("Подготавливаю фото…")
            : apiKey is not null ? UiText.Get("Сообщения и вложения обрабатываются на сервере.")
            : keyNotice ?? UiText.Get("Для чата задайте API-ключ и перезапустите CoreShift."));
    }

    private void ClearClick(object sender, RoutedEventArgs e)
    {
        generation++;
        activeAnswer?.Cancel();
        lineReveal.Finish();
        Transcript.Document.Blocks.Clear();
        history.Clear();
        previousGpuOverclock = false;
        image = null;
        attachDevice = false;
        UpdateControls();
        Question.Focus();
    }

    private void CancelClick(object sender, RoutedEventArgs e) => activeAnswer?.Cancel();

    private void AttachmentClick(object sender, RoutedEventArgs e)
    {
        attachDevice = !attachDevice;
        UpdateControls();
        Question.Focus();
    }

    private void RemoveImageClick(object sender, RoutedEventArgs e)
    {
        image = null;
        UpdateControls();
        Question.Focus();
    }

    private async void PhotoClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = UiText.Get("Изображения PNG, JPEG и BMP") + "|*.png;*.jpg;*.jpeg;*.bmp",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
            await LoadImageAsync(dialog.FileName);
    }

    private void ImageDragOver(object sender, DragEventArgs e)
    {
        e.Effects = apiKey is not null && !busy && !readingImage && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void ImageDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files)
            await LoadImageAsync(files[0]);
    }

    private void AssistantKeyDown(object sender, KeyEventArgs e)
    {
        if (apiKey is null || busy || readingImage || e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control)
            return;
        try
        {
            if (Clipboard.GetImage() is not { } bitmap)
                return;
            e.Handled = true;
            image = AssistantImage.FromClipboard(UiText.Get("Скриншот из буфера"), bitmap);
            UpdateControls();
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or NotSupportedException or ExternalException)
        {
            UpdateControls(UiText.Get("Не удалось прикрепить фото. Выберите PNG, JPEG или BMP до 12 МБ."));
        }
    }

    private async Task LoadImageAsync(string path)
    {
        if (apiKey is null || busy || readingImage)
            return;
        readingImage = true;
        int current = generation;
        string? notice = null;
        UpdateControls();
        try
        {
            var attachment = await Task.Run(() => AssistantImage.Load(path));
            if (generation == current && !closed)
                image = attachment;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                or ArgumentException or NotSupportedException or ExternalException or FileFormatException)
        {
            notice = UiText.Get("Не удалось прикрепить фото. Выберите PNG, JPEG или BMP до 12 МБ.");
        }
        finally
        {
            readingImage = false;
            if (!closed)
            {
                UpdateControls(generation == current ? notice : null);
                Question.Focus();
            }
        }
    }

    private async void SubmitClick(object sender, RoutedEventArgs e) => await SubmitAsync();

    private async void CheckMemoryClick(object sender, RoutedEventArgs e) => await SubmitAsync(checkMemory: true);

    private async Task SubmitAsync(bool checkMemory = false)
    {
        string input = checkMemory ? UiText.Get("Что можно настроить в моей оперативной памяти?") : Question.Text.Trim();
        if (busy || readingImage || (checkMemory && image is not null) || (input.Length == 0 && image is null))
            return;

        string question = input.Length > 0 ? input : UiText.Get("Разбери изображение. Если на нём ошибка, объясни, что проверить.");
        bool includeDevice = attachDevice;
        bool gpuOverclock = !checkMemory && GpuOverclockAdvice.IsRequested(question, previousGpuOverclock);
        var memoryTopic = checkMemory ? MemoryKnowledge.Topic.Tuning
            : !includeDevice && !gpuOverclock && image is null ? MemoryKnowledge.IdentifyTopic(question) : null;
        if (apiKey is null && !gpuOverclock && !memoryTopic.HasValue)
        {
            UpdateControls();
            return;
        }

        bool readConfiguration = memoryTopic.HasValue && (checkMemory || MemoryKnowledge.RequestsLocalConfiguration(question));
        int turnGeneration = generation;
        var attachment = image;
        AddMessage(UiText.Get("Вы"), input, [], attachment: attachment);
        if (!checkMemory)
            Question.Clear();
        attachDevice = false;
        image = null;

        var sources = gpuOverclock || memoryTopic.HasValue ? [] : AssistantService.FindSources(question);
        var links = sources.Select(source => (source.Title, source.Link)).ToArray();
        busy = true;
        UpdateControls(readConfiguration ? UiText.Get("Читаю конфигурацию памяти…")
            : gpuOverclock ? UiText.Get("Проверяю температуру видеокарты…")
            : includeDevice ? UiText.Get("Собираю сведения о ПК…") : null);
        Question.Focus();

        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        activeAnswer = request;
        string? notice = null;
        try
        {
            if (memoryTopic is { } topic)
            {
                var configuration = readConfiguration ? await readMemory().WaitAsync(request.Token) : null;
                if (turnGeneration != generation || closed)
                    return;
                var reply = MemoryKnowledge.Reply(topic, configuration);
                previousGpuOverclock = false;
                RememberReply(question, reply.Text);
                AddMessage(UiText.Get("Шифтер"), reply.Text, reply.Sources.Select(source => (source.Title, source.Url)).ToArray(), reveal: true);
                return;
            }

            string answer;
            if (gpuOverclock)
            {
                float? measured = includeDevice ? await readGpuTemperature().WaitAsync(request.Token) : null;
                answer = GpuOverclockAdvice.Reply(GpuOverclockAdvice.ReportedCoreTemperature(question, previousGpuOverclock), measured);
            }
            else
            {
                string? device = includeDevice ? await readSnapshot(request.Token).WaitAsync(request.Token) : null;
                request.Token.ThrowIfCancellationRequested();
                if (includeDevice)
                    UpdateControls();
                answer = await AssistantService.ReplyAsync(apiKey!, history.ToArray(), question, sources, device, attachment?.Png, request.Token);
            }
            if (turnGeneration != generation || closed)
                return;
            previousGpuOverclock = gpuOverclock;
            RememberReply(attachment is null ? question : question + "\n[Image attached in this previous turn.]", answer);
            AddMessage(UiText.Get("Шифтер"), answer, links, citedOnly: true, formatMarkdown: !gpuOverclock, reveal: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException
                or InvalidOperationException or IOException or Win32Exception or UnauthorizedAccessException)
        {
            if (!closed && turnGeneration == generation)
            {
                notice = request.IsCancellationRequested ? UiText.Get("Ответ остановлен.")
                    : memoryTopic.HasValue ? UiText.Get("Не удалось открыть справку по ОЗУ. Повтори запрос.")
                    : gpuOverclock ? UiText.Get("Не удалось проверить температуру видеокарты.")
                    : ChatError(ex);
                if (!checkMemory && string.IsNullOrWhiteSpace(Question.Text))
                {
                    Question.Text = input;
                    image = attachment;
                    attachDevice = includeDevice;
                }
            }
        }
        finally
        {
            activeAnswer = null;
            busy = false;
            if (!closed)
                UpdateControls(notice);
        }
    }

    private static string ChatError(Exception error) => UiText.Get(error switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => "Сервер отклонил API-ключ. Проверьте ключ.",
        HttpRequestException { StatusCode: HttpStatusCode.PaymentRequired } => "Недостаточно средств на балансе API.",
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "Слишком много запросов. Повторите позже.",
        HttpRequestException { StatusCode: null } => "Не удалось подключиться к серверу. Проверьте интернет.",
        OperationCanceledException => "Сервер не ответил вовремя. Повторите запрос.",
        _ => "Шифтер не смог ответить. Повторите запрос или приложите фото меньшего размера."
    });

    private void RememberReply(string question, string answer)
    {
        history.Add(new("user", question));
        history.Add(new("assistant", answer));
        if (history.Count > 6)
            history.RemoveRange(0, history.Count - 6);
    }

    private void AddMessage(string title, string text, (string Title, Uri Link)[] sources, bool citedOnly = false,
        AssistantImage? attachment = null, bool formatMarkdown = false, bool reveal = false)
    {
        lineReveal.Finish();
        bool following = Transcript.ExtentHeight - Transcript.ViewportHeight - Transcript.VerticalOffset <= 20;
        var message = new Section { Margin = new Thickness(3, 4, 3, 13) };
        var name = new Paragraph(new Run(title)) { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
        name.SetResourceReference(TextElement.ForegroundProperty, "Accent");
        message.Blocks.Add(name);
        if (attachment is not null)
        {
            var thumbnail = new Image
            {
                Source = attachment.Preview, ToolTip = attachment.Name, MaxWidth = 160, MaxHeight = 110,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            System.Windows.Automation.AutomationProperties.SetName(thumbnail, attachment.Name);
            message.Blocks.Add(new BlockUIContainer(thumbnail) { Margin = new Thickness(0, 2, 0, 6) });
        }
        if (text.Length > 0)
        {
            int previousCount = message.Blocks.Count;
            if (formatMarkdown)
                MarkdownDocumentRenderer.Render(message.Blocks, text);
            if (message.Blocks.Count == previousCount)
                message.Blocks.Add(new Paragraph(new Run(text)) { Margin = new Thickness(0) });
        }
        if (sources.Length > 0)
        {
            var links = new Paragraph { Margin = new Thickness(0, 5, 0, 0) };
            for (int i = 0; i < sources.Length; i++)
            {
                if (citedOnly && !text.Contains($"[{i + 1}]", StringComparison.Ordinal))
                    continue;
                var source = sources[i];
                var link = new Hyperlink(new Run($"[{i + 1}] {source.Title}"));
                link.SetResourceReference(TextElement.ForegroundProperty, "Accent");
                link.Click += (_, _) => { using var process = Process.Start(new ProcessStartInfo(source.Link.AbsoluteUri) { UseShellExecute = true }); };
                links.Inlines.Add(link);
                links.Inlines.Add(new Run("   "));
            }
            if (links.Inlines.Count > 0)
                message.Blocks.Add(links);
        }
        var messages = Transcript.Document.Blocks;
        messages.Add(message);
        if (following)
        {
            while (messages.Count > 24 && messages.FirstBlock is { } oldest)
                messages.Remove(oldest);
        }

        bool animate = reveal && Transcript.IsLoaded && UiMotion.CanAnimate(Transcript);
        if (!following && !animate)
            return;

        Transcript.UpdateLayout();
        if (following)
        {
            var heading = name.ContentStart.GetCharacterRect(LogicalDirection.Forward);
            if (!heading.IsEmpty && heading.Bottom >= Transcript.ViewportHeight - 22)
                Transcript.ScrollToVerticalOffset(Transcript.VerticalOffset + heading.Top - 20);
        }
        if (animate)
            lineReveal.Start(name.ContentStart, message.ContentEnd);
    }
}
