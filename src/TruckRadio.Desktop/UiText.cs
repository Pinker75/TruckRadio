// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;

namespace TruckRadio.Desktop;

public sealed record LanguageOption(string Code, string Name);

/// <summary>Presentation-only translations. Canonical state, catalogue names and IDs stay unchanged.</summary>
public sealed class UiText : INotifyPropertyChanged
{
    public static UiText Current { get; } = new();
    private readonly Dictionary<string,string> english;
    private readonly Regex phrases;
    private string language = DefaultLanguage(CultureInfo.CurrentUICulture);
    private string? preferencePath;
    public event PropertyChangedEventHandler? PropertyChanged;
    public IReadOnlyList<LanguageOption> Languages { get; } = [new("ru", "Русский"), new("en", "English")];
    public int Revision { get; private set; }
    public string PersistenceNotice { get; private set; } = "";
    public string Language
    {
        get => language;
        set {
            if (value is not ("ru" or "en") || value == language) return;
            language = value;
            PersistenceNotice = "";
            try { Save(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                PersistenceNotice = "Не удалось сохранить язык. Выбор действует до закрытия плеера.";
            }
            Refresh();
        }
    }

    private UiText()
    {
        using var source = typeof(UiText).Assembly.GetManifestResourceStream("TruckRadio.Desktop.Strings.en.json")!;
        english = JsonSerializer.Deserialize<Dictionary<string,string>>(source)!;
        // Longest phrases take priority; replacements never feed back into the matcher.
        phrases = new Regex("(?<![\\p{L}\\p{N}_])(?:" + string.Join("|", english.Keys.OrderByDescending(k=>k.Length).Select(Regex.Escape)) + ")(?![\\p{L}\\p{N}_])", RegexOptions.CultureInvariant);
    }

    internal static string DefaultLanguage(CultureInfo culture) => culture.TwoLetterISOLanguageName == "ru" ? "ru" : "en";

    internal void Configure(string directory, CultureInfo? culture = null)
    {
        preferencePath = Path.Combine(Path.GetFullPath(directory), "ui-language.json");
        language = DefaultLanguage(culture ?? CultureInfo.CurrentUICulture);
        PersistenceNotice = "";
        try {
            using var file = File.OpenRead(preferencePath);
            if (file.Length is > 0 and <= 1024) {
                using var json = JsonDocument.Parse(file);
                if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.EnumerateObject().Count() == 1 &&
                    json.RootElement.TryGetProperty("language",out var code) && code.ValueKind == JsonValueKind.String &&
                    code.GetString() is "ru" or "en") language = code.GetString()!;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        Refresh();
    }

    private void Save()
    {
        if (preferencePath is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(preferencePath)!);
        var temporary = preferencePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllText(temporary, JsonSerializer.Serialize(new { language }));
            File.Move(temporary, preferencePath, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private void Refresh()
    {
        Revision++;
        PropertyChanged?.Invoke(this, new(nameof(Language)));
        PropertyChanged?.Invoke(this, new(nameof(Revision)));
        PropertyChanged?.Invoke(this, new(nameof(PersistenceNotice)));
    }

    internal bool HasTranslation(string text) => english.ContainsKey(text);
    public string Translate(string text)
    {
        if (language == "ru" || string.IsNullOrEmpty(text)) return text;
        if (english.TryGetValue(text,out var exact)) return exact;
        // Display labels may contain user paths or catalogue city names. Keep those payloads verbatim.
        int log = text.IndexOf("Журнал: ",StringComparison.Ordinal);
        if (log >= 0) return Translate(text[..log]) + "Log: " + text[(log + "Журнал: ".Length)..];
        int nearest = text.IndexOf("ближайшая зона: ",StringComparison.Ordinal);
        if (nearest >= 0) {
            int end = text.IndexOf(" · ",nearest,StringComparison.Ordinal);
            if (end < 0) end = text.Length;
            return Translate(text[..nearest]) + "nearest area: " + text[(nearest + "ближайшая зона: ".Length)..end] + Translate(text[end..]);
        }
        return phrases.Replace(text, match => english[match.Value]);
    }
}

/// <summary>Both source value and language changes refresh the display, even for stored notices.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class LocExtension : MarkupExtension
{
    public string? Text { get; set; }
    public string? Path { get; set; }
    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new MultiBinding { Mode = BindingMode.OneWay, Converter = new TextConverter(Text, Path) };
        binding.Bindings.Add(new Binding(nameof(UiText.Revision)) { Source = UiText.Current });
        if (Path is not null) {
            binding.Bindings.Add(new Binding(Path));
            binding.Bindings.Add(new Binding());
        }
        return binding.ProvideValue(serviceProvider);
    }

    private sealed class TextConverter(string? text, string? path) : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            string raw = text ?? (values.Length > 1 && values[1] != DependencyProperty.UnsetValue ? values[1]?.ToString() ?? "" : "");
            if (values.Length > 2) {
                if (values[2] is RadioViewModel model &&
                    (path == "StationTitle" && model.StationTitleIsName || path == "RegionLabel" && model.RegionLabel != "Регион ещё не определён")) return raw;
                if (values[2] is StationRow row && path == "DisplayName")
                    return row.IsPlaying ? UiText.Current.Translate("Играет") + " · " + row.Entry.Name : row.Entry.Name;
            }
            return UiText.Current.Translate(raw);
        }
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
