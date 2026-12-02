using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using Whisper.net;

namespace FloatingTranslator.Services;

public static class LocalSpeechModels
{
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FloatingTranslator", "models");
    private const string WhisperFile = "ggml-tiny-q5_1.bin";
    private const string SmallFile = "ggml-small-q5_1.bin";
    public const string SmallModel = "Whisper Small Q5";
    private const string VadFile = "ggml-silero-v6.2.0.bin";
    internal static string WhisperPath(string? model) => Path.Combine(DirectoryPath, model == SmallModel ? SmallFile : WhisperFile);
    internal static string VadPath => Path.Combine(DirectoryPath, VadFile);
    public static bool Installed => IsInstalled(null);
    public static bool IsInstalled(string? model) => File.Exists(WhisperPath(model)) && File.Exists(VadPath);

    public static async Task InstallAsync(CancellationToken token, string? model = null)
    {
        Directory.CreateDirectory(DirectoryPath);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(8) };
        var small = model == SmallModel;
        var file = small ? SmallFile : WhisperFile;
        await InstallFileAsync(WhisperPath(model),
            $"https://huggingface.co/ggerganov/whisper.cpp/resolve/0b364b566045a405be7225ee1e415a073e04da77/{file}?download=true",
            small ? "AE85E4A935D7A567BD102FE55AFC16BB595BDB618E11B2FC7591BC08120411BB"
                  : "818710568DA3CA15689E31A743197B520007872FF9576237BDA97BD1B469C3D7").ConfigureAwait(false);
        await InstallFileAsync(VadPath,
            $"https://huggingface.co/ggml-org/whisper-vad/resolve/main/{VadFile}?download=true",
            "2AA269B785EEB53A82983A20501DDF7C1D9C48E33AB63A41391AC6C9F7FB6987").ConfigureAwait(false);

        async Task InstallFileAsync(string path, string address, string expectedHash)
        {
            if (File.Exists(path))
            {
                await using var model = File.OpenRead(path);
                if (Convert.ToHexString(await SHA256.HashDataAsync(model, token).ConfigureAwait(false)) == expectedHash)
                    return;
            }

            var temp = Path.Combine(DirectoryPath, $"{Guid.NewGuid():N}.download");
            try
            {
                // A fresh download URL avoids stale, expired CDN redirects.
                await using (var source = await http.GetStreamAsync($"{address}&t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}", token)
                    .ConfigureAwait(false))
                await using (var destination = File.Create(temp))
                    await source.CopyToAsync(destination, token).ConfigureAwait(false);
                await using (var downloaded = File.OpenRead(temp))
                    if (Convert.ToHexString(await SHA256.HashDataAsync(downloaded, token).ConfigureAwait(false)) != expectedHash)
                        throw new OperationError(UiText.Get("ModelHashError"));
                token.ThrowIfCancellationRequested();
                File.Move(temp, path, overwrite: true);
            }
            finally { File.Delete(temp); }
        }
    }
}

internal sealed class LocalTranscription : ITranscriptionProvider, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WhisperFactory? _factory;
    private string? _loadedModelPath;

    public void Validate(ProviderOptions options)
    {
        if (!LocalSpeechModels.IsInstalled(options.Model))
            throw new OperationError(UiText.Get("GetLocalModels"));
    }

    public Task<string> TranscribeAsync(byte[] wav, Language source, ProviderOptions options, CancellationToken token) =>
        Task.Run(async () =>
        {
            Validate(options);
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var path = LocalSpeechModels.WhisperPath(options.Model);
                if (_factory is null || _loadedModelPath != path)
                {
                    _factory?.Dispose();
                    _factory = null;
                    _factory = WhisperFactory.FromPath(path);
                    _loadedModelPath = path;
                }
                // Whisper uses 50 encoder positions per second. Keep headroom for short live clips.
                var positions = Math.Clamp((wav.Length - 44) / 640 + 64, 256, 1500);
                await using var processor = _factory.CreateBuilder().WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 1, 4))
                    .WithAudioContextSize(positions).WithLanguage(source.Code.Split('-')[0]).WithNoContext()
                    .WithTemperatureInc(0).WithSingleSegment().Build();
                using var input = new MemoryStream(wav);
                var segments = new List<string>();
                await foreach (var segment in processor.ProcessAsync(input, token).ConfigureAwait(false))
                    if (!string.IsNullOrWhiteSpace(segment.Text))
                        segments.Add(segment.Text.Trim());
                return string.Join(" ", segments);
            }
            catch (Exception exception) when (exception is not (OperationCanceledException or OperationError))
            {
                throw new OperationError(UiText.Get("WhisperModelError"));
            }
            finally { _gate.Release(); }
        }, token);

    public void Dispose()
    {
        _factory?.Dispose();
        _gate.Dispose();
    }
}

public sealed class SpeechActivity : IDisposable
{
    private readonly WhisperVadProcessor _detector;
    private SpeechActivity(WhisperVadProcessor detector) => _detector = detector;

    public static SpeechActivity? Open(bool required)
    {
        if (!File.Exists(LocalSpeechModels.VadPath) && !required)
            return null;
        try
        {
            using var factory = WhisperVadFactory.FromPath(LocalSpeechModels.VadPath);
            return new SpeechActivity(factory.CreateBuilder().WithThreshold(.5f).Build());
        }
        catch (Exception) when (!required) { return null; }
        catch (Exception)
        {
            throw new OperationError(UiText.Get("SileroModelError"));
        }
    }

    public byte[]? Filter(byte[] wav)
    {
        using var input = new MemoryStream(wav);
        var speech = _detector.DetectSpeech(input);
        if (speech.Count == 0)
            return null;

        // The app produces PCM16 WAV with a fixed 44-byte header. Keep speech and its immediate context.
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(wav.AsSpan(44));
        var start = Math.Clamp((int)(speech[0].Start.TotalSeconds * PcmConverter.SampleRate) - 1600, 0, samples.Length);
        var end = Math.Clamp((int)Math.Ceiling(speech[^1].End.TotalSeconds * PcmConverter.SampleRate) + 1600, start, samples.Length);
        return end <= start ? null : start == 0 && end == samples.Length ? wav : PcmConverter.Wav(samples[start..end]);
    }

    public void Dispose() => _detector.Dispose();
}
