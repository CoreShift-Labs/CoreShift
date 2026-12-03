using System.Globalization;
using System.Text.RegularExpressions;

namespace SmartResourceDispatcher.Core;

internal static class GpuOverclockAdvice
{
    private const float LimitC = 84;
    private const RegexOptions MatchOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string GpuPattern = @"\b(?:gpu|rtx|gtx|geforce|radeon|видеокарт\w*|видеочип\w*|graphics card|video card|графическ\w*\s+(?:процессор\w*|ядр\w*))\b";
    private const string OtherProbePattern = @"\b(?:cpu|процессор\w*|vrm|vr[ae]m|видеопамят\w*|памят\w*|hot[- ]?spot|junction|memory)\b";
    private static readonly Regex Gpu = new(GpuPattern, MatchOptions);
    private static readonly Regex OtherProbe = new(OtherProbePattern, MatchOptions);
    private static readonly Regex Probe = new($"(?<gpu>{GpuPattern})|{OtherProbePattern}", MatchOptions);
    private static readonly Regex Overclock = new(@"\b(?:overclock\w*|разгон\w*|разогна\w*|оверклок\w*)\b", MatchOptions);
    private static readonly Regex Increase = new(@"\b(?:raise|increase|boost|подня\w*|повы[шс]\w*|увелич\w*|прибав\w*)\b", MatchOptions);
    private static readonly Regex Setting = new(@"\b(?:clock\w*|frequency|frequencies|power limit|частот\w*|лимит\w*)\b", MatchOptions);
    private static readonly Regex Definition = new(@"^\s*(?:что такое|объясни термин|what is|define)\b", MatchOptions);
    private static readonly Regex Reading = new(@"(?<![\w\d.,-])(?<value>\d{1,3}(?:[.,]\d+)?)\s*(?:°\s*(?:[cс]\b|(?!\p{L}))|[cс]\b|градус\w*\b|degrees\s+c(?:elsius)?\b)", MatchOptions);
    private static readonly Regex BareReading = new(@"^\s*(?:а\s+)?(?:(?:если|при|at)\s+)?(?<value>\d{1,3}(?:[.,]\d+)?)\s*[?!.]?\s*$", MatchOptions);
    private static readonly Regex FollowupApproval = new(@"^\s*(?:а\s+)?(?:(?:теперь|тогда|уже)\s+)?(?:можно|стоит|can I|is it safe)\s*\?\s*$", MatchOptions);
    private static readonly Regex TrailingOtherProbe = new(@"^\s*(?:\(?\s*(?:по|на|у|for|at)\s+|\(\s*)?(?:hot[- ]?spot|junction|vram|видеопамят\w*|памят\w*)\b", MatchOptions);

    internal static bool IsRequested(string question, bool followsGpuQuestion = false)
    {
        bool asksToTune = Overclock.IsMatch(question) || (Increase.IsMatch(question) && Setting.IsMatch(question));
        if (Gpu.IsMatch(question))
            return (asksToTune && !Definition.IsMatch(question)) || (followsGpuQuestion && Reading.IsMatch(question));

        return followsGpuQuestion && !OtherProbe.IsMatch(question) &&
            (asksToTune || Reading.IsMatch(question) || BareReading.IsMatch(question) || FollowupApproval.IsMatch(question));
    }

    internal static float? ReportedCoreTemperature(string question, bool followsGpuQuestion = false)
    {
        var readings = Reading.Matches(question);
        float? highest = null;
        foreach (Match reading in readings)
        {
            if (TrailingOtherProbe.IsMatch(question[(reading.Index + reading.Length)..]))
                continue;

            string before = question[..reading.Index];
            int breakAt = before.LastIndexOfAny([';', '!', '?', '\n']);
            Match? probe = Probe.Matches(before[(breakAt + 1)..]).Cast<Match>().LastOrDefault();
            bool core = probe is null ? readings.Count == 1 && !OtherProbe.IsMatch(question) : probe.Groups["gpu"].Success;
            float? value = core ? ParseReading(reading) : null;
            if (value is not null && (highest is null || value > highest))
                highest = value;
        }
        return highest ?? (followsGpuQuestion ? ParseReading(BareReading.Match(question)) : null);
    }

    private static float? ParseReading(Match reading) =>
        float.TryParse(reading.Groups["value"].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                       CultureInfo.InvariantCulture, out float value) && IsValid(value) ? value : null;

    internal static string Reply(float? reported, float? measured)
    {
        float? temperature = IsValid(reported) ? reported : null;
        if (IsValid(measured) && (temperature is null || measured > temperature))
            temperature = measured;

        return temperature switch
        {
            >= LimitC => UiText.Format($"Отложите разгон GPU. Температура ядра {temperature} °C достигла порога CoreShift ({LimitC} °C). Сначала проверьте охлаждение и повторите замер под той же нагрузкой."),
            { } value => UiText.Format($"Температура ядра GPU {value} °C ниже порога CoreShift ({LimitC} °C). Для решения о разгоне проверьте устойчивую температуру под нагрузкой, охлаждение и ограничения вашей модели видеокарты."),
            null => UiText.Get("Для оценки разгона нужен актуальный замер температуры ядра GPU под нагрузкой. Укажите его в °C или прикрепите сведения о ПК с включёнными датчиками. До проверки отложите разгон.")
        };
    }

    private static bool IsValid(float? value) => value is > 0 and < 150;
}
