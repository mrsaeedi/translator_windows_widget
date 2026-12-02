using System.Net;

namespace FloatingTranslator;

public sealed record Language(string Code, bool Rtl = false)
{
    public string Name => UiText.LanguageName(this);
    public string ShortCode => Code.Split('-', 2)[0];
}

public static class Languages
{
    public static readonly Language Detect = new("auto");
    public static readonly Language[] Targets =
    [
        new("fa", true), new("en"), new("ar", true), new("tr"), new("de"), new("fr"),
        new("es"), new("it"), new("ru"), new("sv"), new("hi"), new("zh-Hans"),
        new("ja"), new("ko"), new("ur", true), new("he", true)
    ];
    public static readonly Language[] Sources = [Detect, .. Targets];

    public static Language Source(string? code) =>
        Sources.FirstOrDefault(language => language.Code == code) ?? Detect;

    public static Language Target(string? code) =>
        Targets.FirstOrDefault(language => language.Code == code) ?? Targets[0];

    public static string Display(string code) =>
        Sources.FirstOrDefault(language => language.Code == code)?.Name ?? code;
}

public sealed class ProviderOptions
{
    public string BaseUrl { get; set; } = "";
    public string Model { get; set; } = "";
    public string Region { get; set; } = "";
    public string EncryptedKey { get; set; } = "";

    public bool HasKey => !string.IsNullOrEmpty(EncryptedKey);
}

public sealed class TranslationProfile
{
    public string Kind { get; set; } = "google";
    public ProviderOptions Options { get; set; } = new();
}

public enum PlaybackSpeed { Normal, Slow, Slower }

public sealed class AppSettings
{
    public string TextProvider { get; set; } = "google";
    public List<TranslationProfile> TranslationProfiles { get; set; } = [];
    public int DefaultTranslationProfile { get; set; }
    public string SpeechProvider { get; set; } = "groq";
    public string Source { get; set; } = "auto";
    public string? LastSource { get; set; }
    public string ManualSource { get; set; } = "en";
    public string Target { get; set; } = "fa";
    public bool Dark { get; set; } = true;
    public bool KeepTranslatorOnTop { get; set; } = true;
    public double FontSize { get; set; } = 16;
    public double Opacity { get; set; } = 1;
    public bool StartWithWindows { get; set; }
    public PlaybackSpeed SpeechSpeed { get; set; }
    public string UiLanguage { get; set; } = "fa";
    public string OpenHotkey { get; set; } = "Ctrl+Alt+T";
    public string SelectionHotkey { get; set; } = "Ctrl+Alt+S";
    public string ClipboardHotkey { get; set; } = "Ctrl+Alt+C";
    public string LiveHotkey { get; set; } = "Ctrl+Alt+L";
    public Dictionary<string, ProviderOptions> Providers { get; set; } = DefaultProviders();

    internal Language SelectedSource => Languages.Source(Source == Languages.Detect.Code ? LastSource ?? Source : Source);
    public void RememberLanguages(Language source, Language target)
    {
        LastSource = source.Code;
        Target = target.Code;
        if (source == Languages.Detect)
            return;
        ManualSource = source.Code;
        if (Source != Languages.Detect.Code)
            Source = source.Code;
    }
    internal (string Kind, ProviderOptions Options) ActiveTranslation =>
        TranslationProfiles.ElementAtOrDefault(DefaultTranslationProfile) is { } profile
            ? (profile.Kind, profile.Options)
            : (TextProvider, Providers[TextProvider]);

    internal void PrepareTranslationProfiles()
    {
        if (TranslationProfiles.Count > 0)
            return;
        var defaults = DefaultProviders();
        foreach (var kind in new[] { TextProvider, "google", "azure", "compatible" }.Distinct())
        {
            var options = Providers[kind];
            var initial = defaults[kind];
            if (kind == TextProvider || options.HasKey || options.BaseUrl != initial.BaseUrl ||
                options.Model != initial.Model || options.Region != initial.Region)
                TranslationProfiles.Add(new() { Kind = kind, Options = options });
            Providers[kind] = initial;
        }
    }

    public static Dictionary<string, ProviderOptions> DefaultProviders() => new()
    {
        ["google"] = new() { BaseUrl = "https://translation.googleapis.com/language/translate/v2" },
        ["azure"] = new() { BaseUrl = "https://api.cognitive.microsofttranslator.com" },
        ["compatible"] = new() { BaseUrl = "https://api.groq.com/openai/v1" },
        ["local"] = new() { Model = "Whisper Tiny Q5" },
        ["whisper"] = new() { BaseUrl = "http://127.0.0.1:8000/v1", Model = "whisper-1" },
        ["groq"] = new() { BaseUrl = "https://api.groq.com/openai/v1", Model = "whisper-large-v3-turbo" }
    };
}

public sealed class OperationError(string message, HttpStatusCode? httpStatus = null) : Exception(message)
{
    public HttpStatusCode? HttpStatus { get; } = httpStatus;
    public OperationError At(string stage, string service) => new($"{stage} · {service} — {Message}", HttpStatus);
}
