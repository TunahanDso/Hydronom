using System.ComponentModel;
using System.Globalization;
using System.Text.Json;

namespace Hydronom.Studio.Client.Localization;

/// <summary>UI text from the embedded <c>strings.*.json</c> resources. A missing key is shown as the key itself.</summary>
public sealed class Localizer : INotifyPropertyChanged
{
    public static readonly IReadOnlyList<string> Languages = ["en", "tr"];
    public static Localizer Instance { get; } = new();

    private IReadOnlyDictionary<string, string> _texts;

    public Localizer(string? language = null)
    {
        Language = Normalize(language);
        _texts = ReadResource(Language);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Language { get; private set; }
    public string this[string key] => _texts.TryGetValue(key, out var text) ? text : key;
    /// <summary>The text, or null when the key has none.</summary>
    public string? Find(string key) => _texts.GetValueOrDefault(key);
    public string Format(string key, params object?[] args) => string.Format(CultureInfo.InvariantCulture, this[key], args);

    public void Use(string? language)
    {
        string next = Normalize(language);
        if (next == Language) return;
        _texts = ReadResource(next);
        Language = next;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    public static IReadOnlyDictionary<string, string> ReadResource(string language)
    {
        using var stream = typeof(Localizer).Assembly.GetManifestResourceStream($"Hydronom.Studio.Client.Localization.strings.{language}.json")
            ?? throw new FileNotFoundException($"Language resource '{language}' is missing");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }

    private static string Normalize(string? language)
    {
        string code = string.IsNullOrWhiteSpace(language) ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName : language.Trim().ToLowerInvariant();
        return Languages.Contains(code) ? code : "en";
    }
}
