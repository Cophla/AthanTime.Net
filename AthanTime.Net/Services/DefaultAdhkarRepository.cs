using System.Reflection;
using System.Text.Json;
using AthanTime.Net.Models;
using Microsoft.Extensions.Logging;

namespace AthanTime.Net.Services;

/// <summary>Reads bundled Adhkar with sourced Arabic recitations and meanings in eight languages.</summary>
public sealed class DefaultAdhkarRepository(ILogger<DefaultAdhkarRepository> logger)
{
    private readonly Lazy<List<Entry>> _entries = new(() => _load(logger));

    private static List<Entry> _load(ILogger<DefaultAdhkarRepository> logger)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("AthanTime.Net.Data.default-adhkar.json")
            ?? throw new InvalidOperationException("Bundled Adhkar JSON is missing.");
        var entries = JsonSerializer.Deserialize<Catalog>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })?.Entries
            ?? throw new InvalidOperationException("Bundled Adhkar JSON is invalid.");
        foreach (var entry in entries)
            entry.Meanings = new(entry.Meanings, StringComparer.OrdinalIgnoreCase);
        logger.LogDebug("Loaded {Count} bundled Adhkar texts", entries.Count);
        return entries;
    }

    /// <summary>Returns one language per reading in source order. Arabic uses the original recitation.</summary>
    public IEnumerable<string> GetTexts(string language, AdhkarCategory category, bool includeReadingDetails = false)
    {
        var period = category switch
        {
            AdhkarCategory.General => "any",
            AdhkarCategory.Morning => "morning",
            AdhkarCategory.Evening => "evening",
            _ => string.Empty
        };
        if (period.Length == 0) yield break;
        foreach (var entry in _entries.Value)
        {
            if (entry.Period != period && !(period != "any" && entry.Period == "daily")) continue;
            var text = language.Equals("ar", StringComparison.OrdinalIgnoreCase)
                ? entry.Arabic : entry.Meanings.GetValueOrDefault(language) ?? entry.Meanings["en"];
            if (entry.Repeats > 1) text += FormattableString.Invariant($"\n×{entry.Repeats}");
            if (includeReadingDetails) text += "\n" + entry.Source;
            yield return text;
        }
    }

    private sealed class Catalog { public List<Entry> Entries { get; set; } = []; }
    private sealed class Entry
    {
        public string Period { get; set; } = "any";
        public string Arabic { get; set; } = string.Empty;
        public string Source { get; set; } = string.Empty;
        public int Repeats { get; set; } = 1;
        public Dictionary<string, string> Meanings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
