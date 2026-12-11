using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhotoArchive.App.Localization;

/// <summary>English source keys are stable UI identifiers, never database or option values.</summary>
public sealed class LanguageStore : INotifyPropertyChanged
{
    private static readonly IReadOnlyDictionary<string, string> Swedish = LoadCatalog();
    private static readonly Template[] Templates = Swedish.Where(pair => pair.Key.Contains("{0}", StringComparison.Ordinal))
        .Select(pair => new Template(pair.Key, pair.Value)).OrderByDescending(template => template.Specificity).ToArray();
    private string language = "en";

    public static LanguageStore Current { get; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Language => language;
    public static IReadOnlyDictionary<string, string> SwedishCatalog => Swedish;

    public static string ResolveLanguage(string? savedLanguage, CultureInfo systemCulture) =>
        savedLanguage is "en" or "sv" ? savedLanguage : systemCulture.TwoLetterISOLanguageName == "sv" ? "sv" : "en";

    public void SetLanguage(string value)
    {
        if (value is not ("en" or "sv"))
            throw new ArgumentOutOfRangeException(nameof(value));
        if (language == value) return;
        language = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
    }

    /// <summary>Only call for UI-owned text. Captured paths, names and other data are preserved verbatim.</summary>
    public string Translate(string? source)
    {
        if (source is null) return string.Empty;
        if (language == "en") return source;
        if (Swedish.TryGetValue(source, out var exact)) return exact;
        if (source.Contains('\n')) return string.Join('\n', source.Split('\n').Select(line => Translate(line.TrimEnd('\r'))));
        foreach (var template in Templates)
        {
            var match = template.Pattern.Match(source);
            if (!match.Success) continue;
            var arguments = Enumerable.Range(0, template.ArgumentCount)
                .Select(index => (object)match.Groups[$"p{index}"].Value).ToArray();
            if (template.Source == "Remove filter {0}") arguments[0] = Translate(arguments[0].ToString());
            foreach (var index in template.TermIndices)
            {
                var term = arguments[index].ToString()!;
                arguments[index] = Swedish.GetValueOrDefault(term, term);
            }
            return string.Format(CultureInfo.InvariantCulture, template.Translation, arguments);
        }
        // External tool diagnostics remain verbatim; they are not translation keys.
        return source;
    }

    private static IReadOnlyDictionary<string, string> LoadCatalog()
    {
        using var stream = typeof(LanguageStore).Assembly.GetManifestResourceStream("PhotoArchive.App.Localization.sv.json")
            ?? throw new InvalidOperationException("The Swedish language catalog is missing.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? throw new InvalidOperationException("The Swedish language catalog is empty.");
    }

    private sealed class Template
    {
        public Template(string source, string translation)
        {
            Source = source;
            Translation = translation;
            TermIndices = source switch
            {
                "Status: {0}" or "Kind: {0}" or "Confidence: {0}" or "Date: {0}" or "Unknown date - {0}" or "{0}: {1}%" => [0],
                "{0} ({1})" => [1],
                "{0} will be replaced by {1} on all affected photos. The remaining tag keeps the {2} type." => [2],
                "{0} - {1} confidence - {2}" => [1, 2],
                "{0} | {1}" => [0, 1],
                "{0} visible on this page - {1} matching files - sorted by {2}" => [2],
                "Files found {0} | Processed: {1}/{2} | Elapsed: {3} | ETA: {4}" => [4],
                _ => []
            };
            var tokens = Regex.Matches(source, @"\{(\d+)\}");
            ArgumentCount = tokens.Select(token => int.Parse(token.Groups[1].Value, CultureInfo.InvariantCulture)).Max() + 1;
            var pattern = Regex.Escape(source);
            foreach (var token in tokens.Select(token => token.Value).Distinct())
            {
                var index = token[1..^1];
                // Tag names may themselves contain parenthesized text. The final suffix is the type.
                var capture = source == "{0} ({1})" && index == "0" ? ".*" : ".*?";
                pattern = pattern.Replace(Regex.Escape(token), $"(?<p{index}>{capture})", StringComparison.Ordinal);
            }
            Pattern = new Regex("\\A" + pattern + "\\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(50));
            Specificity = source.Length - tokens.Sum(token => token.Length);
        }

        public string Source { get; }
        public string Translation { get; }
        public Regex Pattern { get; }
        public int ArgumentCount { get; }
        public int Specificity { get; }
        public int[] TermIndices { get; }
    }
}
