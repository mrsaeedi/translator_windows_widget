using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FloatingTranslator;
using FloatingTranslator.Platform;
using FloatingTranslator.Services;
using NAudio.Wave;

var cases = new List<(string Name, Func<Task> Run)>
{
    ("Google detection and Chinese language mapping", Google),
    ("Azure endpoint, category and detection", Azure),
    ("Compatible translation and detected-language JSON", Compatible),
    ("Gemini low-latency captions use the default translation profile", GeminiCaption),
    ("Groq and loopback Whisper multipart WAV", Speech),
    ("HTTP errors, retry-after and cancellation", Failures),
    ("HTTP 503 identifies speech and translation providers", ServiceUnavailable),
    ("DPAPI and settings round trip", Settings),
    ("Hotkey parsing", Hotkeys),
    ("PCM conversion and WAV format", Pcm),
    ("Speech splitting, silence and loopback gap flush", Segmentation),
    ("Automatic translation while typing and manual language mode", TypingTests.RunAsync)
};
if (args.Contains("--desktop", StringComparer.Ordinal))
{
    cases.Add(("Windows selection and replacement with clipboard restoration", DesktopTests.ClipboardAsync));
    cases.Add(("WASAPI capture from the default render device", DesktopTests.LoopbackAsync));
    cases.Add(("Translator window resize, loading indicator, settings and English speech", DesktopTests.TranslatorWindowAsync));
}
var localSample = Array.IndexOf(args, "--local-speech");
if (localSample >= 0 && localSample + 1 < args.Length)
    cases.Add(("Local Whisper speed and speech detection with music", () => LocalSpeech(args[localSample + 1],
        args.Contains("--small-speech", StringComparer.Ordinal))));

int failures = 0;
foreach (var (name, run) in cases)
{
    try { await run(); Console.WriteLine($"PASS {name}"); }
    catch (Exception exception) { failures++; Console.Error.WriteLine($"FAIL {name}: {exception}"); }
}
return failures == 0 ? 0 : 1;

static async Task Google()
{
    var settings = Profile("google");
    using var http = Client(async (request, token) =>
    {
        Equal("https://translation.googleapis.com/language/translate/v2", request.RequestUri!.AbsoluteUri);
        Equal("test-key", request.Headers.GetValues("X-Goog-Api-Key").Single());
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        Equal("zh-CN", json.RootElement.GetProperty("target").GetString());
        Equal("سلام", json.RootElement.GetProperty("q").GetString());
        Equal(false, json.RootElement.TryGetProperty("source", out _));
        return Reply("""{"data":{"translations":[{"translatedText":"你好 &amp; welcome","detectedSourceLanguage":"fa"}]}}""");
    });
    var result = await new TranslationService(new(http)).TranslateAsync("سلام", Languages.Detect, Languages.Target("zh-Hans"), settings, default);
    Equal("你好 & welcome", result.Text);
    Equal("fa", result.DetectedLanguage);
}

static async Task Azure()
{
    var settings = Profile("azure");
    settings.Providers["azure"].Region = "swedencentral";
    settings.Providers["azure"].Model = "category identifier";
    using var http = Client(async (request, token) =>
    {
        Equal("/translate?api-version=3.0&to=fa&category=category%20identifier", request.RequestUri!.PathAndQuery);
        Equal("test-key", request.Headers.GetValues("Ocp-Apim-Subscription-Key").Single());
        Equal("swedencentral", request.Headers.GetValues("Ocp-Apim-Subscription-Region").Single());
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        Equal("Hello", json.RootElement[0].GetProperty("text").GetString());
        return Reply("""[{"detectedLanguage":{"language":"en"},"translations":[{"text":"سلام","to":"fa"}]}]""");
    });
    var result = await new TranslationService(new(http)).TranslateAsync("Hello", Languages.Detect, Languages.Target("fa"), settings, default);
    Equal("سلام", result.Text);
    Equal("en", result.DetectedLanguage);
}

static async Task Compatible()
{
    var settings = Profile("compatible");
    settings.Providers["compatible"].Model = "example-model";
    using var http = Client(async (request, token) =>
    {
        Equal("/openai/v1/chat/completions", request.RequestUri!.AbsolutePath);
        Equal("Bearer test-key", request.Headers.Authorization?.ToString());
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        Equal("example-model", json.RootElement.GetProperty("model").GetString());
        Equal("سلام", json.RootElement.GetProperty("messages")[1].GetProperty("content").GetString());
        return Reply("""{"choices":[{"message":{"content":"```json\n{\"translation\":\"Hello\",\"source_language\":\"fa\"}\n```"}}]}""");
    });
    var result = await new TranslationService(new(http)).TranslateAsync("سلام", Languages.Detect, Languages.Target("en"), settings, default);
    Equal("Hello", result.Text);
    Equal("fa", result.DetectedLanguage);
}

static async Task Speech()
{
    var settings = Profile("groq");
    var wave = PcmConverter.Wav([101, -202]);
    var invocations = 0;
    using var http = Client(async (request, token) =>
    {
        var local = invocations++ == 1;
        Equal(local ? "/v1/audio/transcriptions" : "/openai/v1/audio/transcriptions", request.RequestUri!.AbsolutePath);
        Equal(local ? null : "Bearer test-key", request.Headers.Authorization?.ToString());
        var parts = ((MultipartFormDataContent)request.Content!).ToArray();
        Equal(4, parts.Length);
        Equal("audio/wav", parts[0].Headers.ContentType?.MediaType);
        var uploaded = await parts[0].ReadAsByteArrayAsync(token);
        Equal(true, wave.SequenceEqual(uploaded));
        Equal(local ? "whisper-1" : "whisper-large-v3-turbo", await parts[1].ReadAsStringAsync(token));
        Equal("fa", await parts[3].ReadAsStringAsync(token));
        return Reply("""{"text":" آزمایش صوتی "}""");
    });
    var service = new TranscriptionService(new(http));
    try
    {
        service.Validate(new AppSettings());
        throw new Exception("Groq accepted a missing API key.");
    }
    catch (OperationError ex) { Equal("کلید Groq را در تنظیمات ← گفتار و زیرنویس وارد کنید.", ex.Message); }
    Equal("آزمایش صوتی", await service.TranscribeAsync(wave, Languages.Source("fa"), settings, default));
    settings.SpeechProvider = "whisper";
    Equal("آزمایش صوتی", await service.TranscribeAsync(wave, Languages.Source("fa"), settings, default));
}

static async Task Failures()
{
    var settings = Profile("google");
    using var http = Client((_, _) =>
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
        return Task.FromResult(response);
    });
    var translation = new TranslationService(new(http));
    await Throws<OperationError>(() => Translate(translation), "7");
    await Throws<OperationError>(() => translation.TranslateAsync(new string('x', 5001), Languages.Detect, Languages.Target("fa"), settings, default), "۵۰۰۰");
    await Throws<OperationError>(() => Task.Run(() => ProviderClient.Endpoint("http://example.test/api")), "HTTPS");
    using var offline = Client((_, _) => throw new HttpRequestException("secret details"));
    await Throws<OperationError>(() => Translate(new(new(offline))), "اینترنت");
    using var badJson = Client((_, _) => Task.FromResult(Reply("""{"data":{"translations":[]}}""")));
    await Throws<OperationError>(() => Translate(new(new(badJson))), "ساختار");
    using var slow = Client(async (_, token) => { await Task.Delay(Timeout.Infinite, token); return Reply("{}"); });
    using var cancellation = new CancellationTokenSource(100);
    await Throws<OperationCanceledException>(() => Translate(new(new(slow)), cancellation.Token));

    Task Translate(TranslationService service, CancellationToken token = default) =>
        service.TranslateAsync("test", Languages.Detect, Languages.Target("fa"), settings, token);
}

static async Task LocalSpeech(string file, bool small)
{
    var speechModel = small ? LocalSpeechModels.SmallModel : "Whisper Tiny Q5";
    await LocalSpeechModels.InstallAsync(default, speechModel);
    using var voice = new WaveFileReader(file);
    Equal(16_000, voice.WaveFormat.SampleRate);
    Equal(16, voice.WaveFormat.BitsPerSample);
    Equal(1, voice.WaveFormat.Channels);
    var speechBytes = new byte[3 * PcmConverter.SampleRate * 2];
    voice.ReadExactly(speechBytes);
    var speech = new short[speechBytes.Length / 2];
    var accompaniment = new short[speech.Length];
    var random = new Random(87);
    for (var index = 0; index < speech.Length; index++)
    {
        var time = index / (double)PcmConverter.SampleRate;
        var chord = Math.Sin(time * Math.Tau * 180) + Math.Sin(time * Math.Tau * 270) + Math.Sin(time * Math.Tau * 360);
        var envelope = Math.Sin(time * Math.Tau * 2) * .25 + .75;
        accompaniment[index] = (short)(chord * envelope * 780 + random.Next(-850, 850));
        var original = BinaryPrimitives.ReadInt16LittleEndian(speechBytes.AsSpan(index * 2));
        speech[index] = (short)Math.Clamp(original + accompaniment[index], short.MinValue, short.MaxValue);
    }

    using var activity = SpeechActivity.Open(required: true)!;
    Equal<byte[]?>(null, activity.Filter(PcmConverter.Wav(accompaniment)));
    var filtered = activity.Filter(PcmConverter.Wav(speech)) ?? throw new Exception("Speech mixed with accompaniment was rejected.");
    using var http = Client((_, _) => throw new Exception("Local speech attempted an HTTP call."));
    using var service = new TranscriptionService(new(http));
    var settings = new AppSettings { SpeechProvider = "local" };
    settings.Providers["local"].Model = speechModel;
    for (var run = 0; run < 3; run++)
    {
        var start = Stopwatch.GetTimestamp();
        var text = await service.TranscribeAsync(filtered, Languages.Source("en"), settings, default);
        if (!text.Contains("american", StringComparison.OrdinalIgnoreCase) &&
            !text.Contains("fellow", StringComparison.OrdinalIgnoreCase))
            throw new Exception($"The actual speech was not transcribed: {text}");
        Console.WriteLine($"Local Whisper on a 3 s sample, run {run + 1}: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms ({text})");
    }
    await TypingTests.RunMicrophoneAsync(PcmConverter.Wav(speech));
    Console.WriteLine("Simulated microphone translated while recording and stopped after 10 seconds without speech.");
}

static async Task GeminiCaption()
{
    var settings = new AppSettings
    {
        DefaultTranslationProfile = 1,
        TranslationProfiles =
        [
            new() { Kind = "google", Options = AppSettings.DefaultProviders()["google"] },
            new() { Kind = "compatible", Options = new()
            {
                BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai/",
                Model = "gemini-2.5-flash", EncryptedKey = Dpapi.Protect("caption-test")
            } }
        ]
    };
    using var http = Client(async (request, token) =>
    {
        Equal("generativelanguage.googleapis.com", request.RequestUri!.Host);
        Equal("caption-test", request.Headers.Authorization?.Parameter);
        using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        Equal("none", payload.RootElement.GetProperty("reasoning_effort").GetString());
        return Reply("""{"choices":[{"message":{"content":"سلام دنیا"}}]}""");
    });
    var translation = new TranslationService(new(http));
    translation.Validate(settings);
    var result = await translation.TranslateAsync("Hello world", Languages.Source("en"), Languages.Target("fa"),
        settings, default, liveCaption: true);
    Equal("سلام دنیا", result.Text);
    Equal("Gemini", TranslationService.Name(settings));
}

static async Task ServiceUnavailable()
{
    using var http = Client((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
    var settings = Profile("groq");
    settings.TextProvider = "compatible";
    settings.Providers["compatible"] = new ProviderOptions
    {
        BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai",
        Model = "test-model",
        EncryptedKey = Dpapi.Protect("test-api-key")
    };
    using var speech = new TranscriptionService(new(http));
    var translation = new TranslationService(new(http));
    await Check(() => speech.TranscribeAsync(PcmConverter.Wav([1, 2]), Languages.Detect, settings, default),
        "تبدیل گفتار به متن · Groq");
    await Check(() => translation.TranslateAsync("test", Languages.Detect, Languages.Target("fa"), settings, default),
        "ترجمهٔ متن · Gemini");

    static async Task Check(Func<Task> run, string label)
    {
        try { await run(); }
        catch (OperationError error)
        {
            Equal<HttpStatusCode?>(HttpStatusCode.ServiceUnavailable, error.HttpStatus);
            Equal(true, error.Message.StartsWith(label) && error.Message.Contains("503"));
            return;
        }
        throw new Exception($"Missing HTTP 503 for {label}.");
    }
}

static Task Settings()
{
    var directory = Directory.CreateTempSubdirectory("floating-translator-tests-");
    try
    {
        var settings = Profile("google");
        Equal("fa", settings.UiLanguage);
        settings.Dark = false;
        settings.UiLanguage = "en";
        settings.SpeechSpeed = PlaybackSpeed.Slow;
        settings.RememberLanguages(Languages.Source("de"), Languages.Target("en"));
        var store = new SettingsStore(directory.FullName);
        store.Save(settings);
        Equal(false, File.ReadAllText(Path.Combine(directory.FullName, "settings.json")).Contains("test-key"));
        var restored = store.Load();
        Equal(false, restored.Dark);
        Equal("en", restored.UiLanguage);
        Equal(PlaybackSpeed.Slow, restored.SpeechSpeed);
        Equal("auto", restored.Source);
        Equal("de", restored.LastSource);
        Equal("de", restored.ManualSource);
        Equal("en", restored.Target);
        restored.RememberLanguages(Languages.Detect, Languages.Target("fa"));
        store.Save(restored);
        Equal("auto", store.Load().LastSource);
        Equal("de", store.Load().ManualSource);
        Equal("test-key", Dpapi.Unprotect(restored.Providers["google"].EncryptedKey));
        Equal("", Dpapi.Unprotect(restored.Providers["azure"].EncryptedKey));
    }
    finally { directory.Delete(recursive: true); }
    return Task.CompletedTask;
}

static async Task Hotkeys()
{
    Equal(new Hotkey(3, 0x54), Hotkey.Parse("Alt+Ctrl+T"));
    Equal(new Hotkey(5, 0x39), Hotkey.Parse("Shift+Alt+9"));
    Equal<Hotkey?>(null, Hotkey.Parse(""));
    await Throws<OperationError>(() => Task.Run(() => Hotkey.Parse("Ctrl+Ctrl+T")));
    await Throws<OperationError>(() => Task.Run(() => Hotkey.Parse("T")));
}

static Task Pcm()
{
    var mono = new List<short>();
    var pcm = new PcmConverter(WaveFormat.CreateIeeeFloatWaveFormat(48_000, 2), mono.Add);
    var stereo = new byte[48_000 * 8];
    for (var index = 0; index < stereo.Length; index += 8)
    {
        BinaryPrimitives.WriteSingleLittleEndian(stereo.AsSpan(index), .5f);
        BinaryPrimitives.WriteSingleLittleEndian(stereo.AsSpan(index + 4), .25f);
    }
    pcm.Convert(stereo.AsSpan(0, 12008));
    pcm.Convert(stereo.AsSpan(12008));
    Equal(16_000, mono.Count);
    Equal((short)12287, mono[0]);
    var wave = PcmConverter.Wav(mono.ToArray());
    Equal("RIFF", Encoding.ASCII.GetString(wave[..4]));
    Equal(16_000, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24)));
    Equal(32_000, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(40)));
    Equal(32_044, wave.Length);
    return Task.CompletedTask;
}

static Task Segmentation()
{
    var waves = new List<byte[]>();
    var engine = new SpeechSegmenter(waves.Add);
    Feed(0, 1_600);
    Feed(4500, 640);
    Feed(0, 16_000);
    Equal(0, waves.Count);
    Feed(5000, 7_000);
    Feed(0, 8_000);
    Equal(1, waves.Count);
    Feed(4500, 21_000);
    engine.Flush();
    Equal(2, waves.Count);
    Feed(6000, 100_000);
    Equal(4, waves.Count);
    Equal(96_044, waves[2].Length);
    return Task.CompletedTask;

    void Feed(short sample, int length) { for (var i = 0; i < length; i++) engine.Add(sample); }
}

static AppSettings Profile(string id)
{
    var settings = new AppSettings();
    if (id is "google" or "azure" or "compatible") settings.TextProvider = id;
    else settings.SpeechProvider = id;
    settings.Providers[id].EncryptedKey = Dpapi.Protect("test-key");
    return settings;
}

static HttpClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) => new(new Handler(send));
static HttpResponseMessage Reply(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"Expected '{expected}', got '{actual}'.");
}

static async Task Throws<T>(Func<Task> run, string? messagePart = null) where T : Exception
{
    try { await run(); }
    catch (T exception) when (messagePart is null || exception.Message.Contains(messagePart, StringComparison.Ordinal)) { return; }
    throw new Exception($"Expected {typeof(T).Name}.");
}

sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        send(request, cancellationToken);
}
