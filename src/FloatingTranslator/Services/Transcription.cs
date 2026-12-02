using System.Net.Http;
using System.Net.Http.Headers;

namespace FloatingTranslator.Services;

public interface ITranscriptionProvider
{
    void Validate(ProviderOptions options);
    Task<string> TranscribeAsync(byte[] wav, Language source, ProviderOptions options, CancellationToken token);
}

public sealed class TranscriptionService : IDisposable
{
    private readonly LocalTranscription _local = new();
    private readonly Dictionary<string, ITranscriptionProvider> _providers;

    public TranscriptionService(ProviderClient client) => _providers = new()
    {
        ["local"] = _local,
        ["whisper"] = new WhisperTranscription(client),
        ["groq"] = new WhisperTranscription(client, groq: true)
    };

    public void Validate(AppSettings settings) =>
        _providers[settings.SpeechProvider].Validate(settings.Providers[settings.SpeechProvider]);

    public async Task<string> TranscribeAsync(byte[] wav, Language source, AppSettings settings, CancellationToken token)
    {
        try
        {
            return await _providers[settings.SpeechProvider].TranscribeAsync(wav, source,
                settings.Providers[settings.SpeechProvider], token).ConfigureAwait(false);
        }
        catch (OperationError error) { throw error.At(UiText.Get("TranscriptionStage"), Name(settings)); }
    }

    public static string Name(AppSettings settings) => settings.SpeechProvider switch
    {
        "local" => UiText.Get("LocalWhisper"), "groq" => "Groq", _ => "Whisper"
    };

    public void Dispose() => _local.Dispose();
}

internal sealed class WhisperTranscription(ProviderClient client, bool groq = false) : ITranscriptionProvider
{
    public void Validate(ProviderOptions options)
    {
        ProviderClient.Model(options);
        Key(options, ProviderClient.Endpoint(options.BaseUrl));
    }

    public async Task<string> TranscribeAsync(byte[] wav, Language source, ProviderOptions options, CancellationToken token)
    {
        var address = ProviderClient.Endpoint(options.BaseUrl, "/audio/transcriptions");
        using var request = new HttpRequestMessage(HttpMethod.Post, address);
        ProviderClient.Bearer(request, Key(options, address));
        var content = new MultipartFormDataContent();
        request.Content = content;
        var file = new ByteArrayContent(wav);
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        content.Add(file, "file", "speech.wav");
        content.Add(new StringContent(ProviderClient.Model(options)), "model");
        content.Add(new StringContent("json"), "response_format");
        if (source != Languages.Detect)
            content.Add(new StringContent(source.Code.Split('-')[0]), "language");
        using var data = await client.SendAsync(request, token).ConfigureAwait(false);
        return ProviderClient.Read(data, root => root.GetProperty("text").GetString()?.Trim() ?? "");
    }

    private string Key(ProviderOptions options, Uri address) =>
        ProviderClient.Key(options, address, localOptional: !groq, missingMessage: groq
            ? UiText.Get("MissingGroqKey")
            : UiText.Get("MissingWhisperKey"));
}
