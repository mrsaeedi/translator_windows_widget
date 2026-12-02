using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using Windows.Media.SpeechSynthesis;

namespace FloatingTranslator.Platform;

internal sealed class TextSpeech : IDisposable
{
    private CancellationTokenSource? _pending;
    private (string Text, string Language, bool Output, PlaybackSpeed Speed)? _lastPlayback;
    private bool _lastWasSlow;
    private SoundPlayer? _player;
    private MemoryStream? _audio;

    public static Language? SupportedLanguage(string? code)
    {
        var primary = code?.Split('-', 2)[0].ToLowerInvariant();
        return primary is "en" or "fr" or "de" or "es" or "it" ? Languages.Target(primary) : null;
    }

    public async Task SpeakAsync(string text, Language language, bool output, PlaybackSpeed speed)
    {
        _pending?.Cancel();
        StopPlayback();
        using var request = new CancellationTokenSource();
        _pending = request;
        var playback = (text, language.Code, output, speed);
        bool slow = _lastPlayback == playback && !_lastWasSlow;
        _lastPlayback = playback;
        _lastWasSlow = slow;

        try
        {
            bool Matches(VoiceInformation voice) => SupportedLanguage(voice.Language) == language;
            var preferred = SpeechSynthesizer.DefaultVoice;
            var voice = preferred is not null && Matches(preferred)
                ? preferred : SpeechSynthesizer.AllVoices.FirstOrDefault(Matches);
            if (voice is null)
                throw new OperationError(UiText.Format("VoiceMissing", UiText.LanguageName(language)));

            using var synthesizer = new SpeechSynthesizer { Voice = voice };
            int level = Math.Min((int)PlaybackSpeed.Slower, (int)speed + (slow ? 1 : 0));
            synthesizer.Options.SpeakingRate = 1 - 0.18 * level;
            using var wav = await synthesizer.SynthesizeTextToStreamAsync(text).AsTask(request.Token);
            using var stream = wav.AsStreamForRead();
            var buffer = new MemoryStream();
            try
            {
                await stream.CopyToAsync(buffer, request.Token);
                request.Token.ThrowIfCancellationRequested();
                buffer.Position = 0;
                _audio = buffer;
                _player = new SoundPlayer(buffer);
                _player.Play();
            }
            finally
            {
                if (_audio != buffer)
                    buffer.Dispose();
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or IOException or ArgumentException)
        {
            if (!request.IsCancellationRequested)
            {
                StopPlayback();
                throw new OperationError(UiText.Get("VoicePlaybackError"));
            }
        }
        finally
        {
            if (_pending == request)
                _pending = null;
        }
    }

    private void StopPlayback()
    {
        _player?.Stop();
        _player?.Dispose();
        _player = null;
        _audio?.Dispose();
        _audio = null;
    }

    public void Dispose()
    {
        _pending?.Cancel();
        StopPlayback();
    }
}
