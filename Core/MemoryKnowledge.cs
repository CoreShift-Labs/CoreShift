using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SmartResourceDispatcher.Core;

internal static partial class MemoryKnowledge
{
    internal enum Topic { Tuning, Speed, Xmp, Expo }

    internal sealed record Source(string Title, Uri Url, DateOnly CheckedOn);
    internal sealed record HardwareMatch(string BoardManufacturer, string BoardModel, string ProcessorModel);
    internal sealed record Card(string Id, Topic[] Topics, string Ru, string En, Source[] Sources,
        HardwareMatch? Match = null, uint? DocumentedMaxMtps = null);
    internal sealed record Module(string Slot, string? Model, string? Type, uint? ConfiguredSpeed);
    internal sealed record Configuration(string? BoardManufacturer, string? BoardModel, string? Processor, Module[] Modules);
    internal sealed record Answer(string Text, Source[] Sources);

    private sealed record Catalog(int SchemaVersion, Card[] Cards);
    private static readonly Lazy<Card[]> cards = new(LoadCards);
    internal static IReadOnlyList<Card> Cards => cards.Value;

    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    internal static Topic? IdentifyTopic(string question)
    {
        var words = Words().Matches(question.ToLowerInvariant()).Select(match => match.Value).ToArray();
        if (words.Contains("xmp"))
            return Topic.Xmp;
        if (words.Contains("expo"))
            return Topic.Expo;

        bool memory = words.Any(word => word is "озу" or "ram" or "memory" ||
            StartsWithAny(word, "оператив", "памят", "ddr"));
        bool windowsMemory = words.Any(word => word is "pagefile" or "commit" or "swap" ||
            StartsWithAny(word, "подкач", "утечк", "освобод", "очист", "нехват"));
        if (!memory || windowsMemory)
            return null;
        if (words.Any(word => StartsWithAny(word, "разгон", "разогн", "overclock", "тайминг", "timing", "вольтаж", "напряжен", "voltage", "tun", "настро")))
            return Topic.Tuning;
        if (words.Any(word => word is "мт" or "mt" or "mhz" or "мгц" ||
                StartsWithAny(word, "скорост", "частот", "speed", "frequenc")))
            return Topic.Speed;
        return null;
    }

    internal static bool RequestsLocalConfiguration(string question) => Words().Matches(question.ToLowerInvariant())
        .Any(word => word.Value is "мне" or "меня" or "мой" or "моего" or "моей" or "мою" or "моём" or "моем" or "my");

    internal static Answer Reply(Topic topic, Configuration? configuration)
    {
        var platform = configuration is null ? null : Cards.FirstOrDefault(card => card.Topics.Contains(topic) &&
            card.Match is { } match && Matches(match, configuration));
        var guidance = platform ?? Cards.First(card => card.Match is null && card.Topics.Contains(topic));
        var parts = new List<string>(4);
        if (configuration is not null)
            parts.Add(DescribeConfiguration(configuration));

        parts.Add(UiText.IsEnglish ? guidance.En : guidance.Ru);

        if (configuration is null)
        {
            parts.Add(UiText.Get("Чтобы сверить настройки с этим ПК, запусти «Проверить мою ОЗУ»."));
        }
        else if (platform is null && topic is Topic.Tuning or Topic.Speed)
        {
            parts.Add(UiText.Get("Проверенного предела скорости для этой конфигурации пока нет в базе CoreShift. Сверь характеристики по модели платы и процессора."));
        }
        else if (platform?.DocumentedMaxMtps is uint limit && configuration.Modules.Length > 0)
        {
            if (configuration.Modules.All(module => module.ConfiguredSpeed == limit))
                parts.Add(UiText.Get("По данным Windows память уже работает на максимальной скорости, указанной в этих спецификациях."));
            else if (configuration.Modules.Any(module => module.ConfiguredSpeed > limit))
                parts.Add(UiText.Get("Windows сообщает скорость выше заявленной в спецификациях. Сверь показания с текущим режимом в UEFI."));
        }

        return new Answer(string.Join("\n\n", parts), guidance.Sources);
    }

    private static bool StartsWithAny(string word, params string[] prefixes) =>
        prefixes.Any(prefix => word.StartsWith(prefix, StringComparison.Ordinal));

    private static bool Matches(HardwareMatch match, Configuration configuration) =>
        string.Equals(match.BoardManufacturer, configuration.BoardManufacturer?.Trim(), StringComparison.OrdinalIgnoreCase) &&
        string.Equals(match.BoardModel, configuration.BoardModel?.Trim(), StringComparison.OrdinalIgnoreCase) &&
        configuration.Processor is { } processor && Regex.IsMatch(processor,
            $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(match.ProcessorModel)}(?![\p{{L}}\p{{N}}-])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string DescribeConfiguration(Configuration configuration)
    {
        string unavailable = UiText.Get("Недоступно");
        string board = string.Join(" ", new[] { configuration.BoardManufacturer, configuration.BoardModel }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        var lines = new List<string>
        {
            UiText.Get("Показания этого ПК"),
            UiText.Format($"Плата и процессор: {(board.Length == 0 ? unavailable : board)} · {configuration.Processor ?? unavailable}")
        };
        foreach (var module in configuration.Modules)
        {
            string speed = module.ConfiguredSpeed is uint rate && rate > 0 ? UiText.Format($"{rate:N0} МТ/с") : unavailable;
            lines.Add(UiText.Format($"{module.Slot}: {module.Model ?? unavailable} · {module.Type ?? unavailable} · настроено {speed}"));
        }
        if (configuration.Modules.Length == 0)
            lines.Add(UiText.Get("Windows не предоставила маркировку и скорость модулей. Укажи данные из UEFI или со стикера на планке."));
        else if (configuration.Modules.Any(module => module.Model is null))
            lines.Add(UiText.Get("Для проверки профиля уточни точную маркировку модулей в UEFI или на стикере."));
        return string.Join('\n', lines);
    }

    private static Card[] LoadCards()
    {
        using var stream = typeof(MemoryKnowledge).Assembly.GetManifestResourceStream("CoreShift.Knowledge.Memory.json")
            ?? throw new InvalidOperationException("The memory knowledge catalog is missing.");
        var settings = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        settings.Converters.Add(new JsonStringEnumConverter<Topic>(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        return JsonSerializer.Deserialize<Catalog>(stream, settings) is { SchemaVersion: 1 } catalog
            ? catalog.Cards : throw new InvalidOperationException("The memory knowledge schema is unsupported.");
    }
}
