using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Threading.Channels;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace FloatingTranslator.Services;

// WASAPI always retains the endpoint mix format. Convert to the 16 kHz mono format sent to speech providers.
public sealed class PcmConverter(WaveFormat format, Action<short> output)
{
    public const int SampleRate = 16_000;
    private readonly WaveFormat _format = format is WaveFormatExtensible extended ? extended.ToStandardWaveFormat() : format;
    private int _phase;
    private int _count;
    private float _sum;

    public void Convert(ReadOnlySpan<byte> bytes)
    {
        int width = _format.BitsPerSample / 8;
        if (_format.Encoding == WaveFormatEncoding.IeeeFloat && width != 4 ||
            _format.Encoding == WaveFormatEncoding.Pcm && width is not (2 or 3 or 4) ||
            _format.Encoding is not (WaveFormatEncoding.Pcm or WaveFormatEncoding.IeeeFloat))
            throw new OperationError(UiText.Get("UnsupportedAudio"));

        for (var offset = 0; offset + _format.BlockAlign <= bytes.Length; offset += _format.BlockAlign)
        {
            float mono = 0;
            for (var channel = 0; channel < _format.Channels; channel++)
            {
                var span = bytes[(offset + channel * width)..];
                mono += _format.Encoding == WaveFormatEncoding.IeeeFloat
                    ? BinaryPrimitives.ReadSingleLittleEndian(span)
                    : width switch
                    {
                        2 => BinaryPrimitives.ReadInt16LittleEndian(span) / 32768f,
                        3 => ((span[0] | span[1] << 8 | (sbyte)span[2] << 16)) / 8388608f,
                        _ => BinaryPrimitives.ReadInt32LittleEndian(span) / 2147483648f
                    };
            }
            _sum += mono / _format.Channels;
            _count++;
            _phase += SampleRate;
            if (_phase < _format.SampleRate)
                continue;

            var sample = (short)(Math.Clamp(float.IsFinite(_sum) ? _sum / _count : 0, -1, 1) * short.MaxValue);
            while (_phase >= _format.SampleRate)
            {
                output(sample);
                _phase -= _format.SampleRate;
            }
            _sum = 0;
            _count = 0;
        }
    }

    public static byte[] Wav(ReadOnlySpan<short> samples)
    {
        using var buffer = new MemoryStream(44 + samples.Length * sizeof(short));
        using var writer = new BinaryWriter(buffer);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples.Length * sizeof(short));
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(SampleRate);
        writer.Write(SampleRate * sizeof(short));
        writer.Write((short)sizeof(short));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples.Length * sizeof(short));
        foreach (var sample in samples)
            writer.Write(sample);
        return buffer.ToArray();
    }
}

public sealed class SpeechSegmenter(Action<byte[]> emit, bool shorterSegments = false, bool liveCaption = false)
{
    private const int FrameSize = PcmConverter.SampleRate / 50;
    private const int MaxFrames = 150;
    private const int EndSilence = 19;
    private readonly short[] _frame = new short[FrameSize];
    private readonly Queue<short[]> _lead = new(7);
    private readonly short[] _segment = new short[FrameSize * MaxFrames];
    private int _framePosition;
    private int _frames;
    private int _voicedFrames;
    private int _quietFrames;
    private int _attack;
    private double _noiseFloor = 115;

    public void Add(short sample)
    {
        _frame[_framePosition++] = sample;
        if (_framePosition < FrameSize)
            return;

        _framePosition = 0;
        double energy = 0;
        foreach (var value in _frame)
            energy += value * (double)value;
        var rms = Math.Sqrt(energy / FrameSize);
        var voiced = rms >= Math.Clamp(_noiseFloor * 2.8, 240, 1_000);

        if (_frames == 0)
        {
            if (!voiced)
                _noiseFloor = .98 * _noiseFloor + .02 * rms;
            if (_lead.Count == 7)
                _lead.Dequeue();
            _lead.Enqueue((short[])_frame.Clone());
            _attack = voiced ? _attack + 1 : 0;
            if (_attack < 3)
                return;
            foreach (var frame in _lead)
                frame.CopyTo(_segment, _frames++ * FrameSize);
            _lead.Clear();
            _voicedFrames = _attack;
            return;
        }

        _frame.CopyTo(_segment, _frames++ * FrameSize);
        _voicedFrames += voiced ? 1 : 0;
        _quietFrames = voiced ? 0 : _quietFrames + 1;
        if (_frames == (shorterSegments ? 105 : MaxFrames) || _quietFrames == (liveCaption ? 16 : EndSilence))
            Flush();
    }

    public void Flush()
    {
        if (_voicedFrames >= 10)
        {
            var usedFrames = _frames - Math.Max(0, _quietFrames - 5);
            emit(PcmConverter.Wav(_segment.AsSpan(0, usedFrames * FrameSize)));
        }
        _frames = _quietFrames = _voicedFrames = _framePosition = _attack = 0;
        _lead.Clear();
    }
}

public interface IAudioCapture
{
    Task ListenAsync(Func<byte[], CancellationToken, Task> process, CancellationToken token,
        bool shorterSegments = false, Task? stopMicrophone = null,
        Func<byte[], byte[]?>? filter = null, Action? microphoneStopped = null);
}

public sealed class AudioCapture : IAudioCapture
{
    public async Task ListenAsync(Func<byte[], CancellationToken, Task> process, CancellationToken token,
        bool shorterSegments = false, Task? stopMicrophone = null,
        Func<byte[], byte[]?>? filter = null, Action? microphoneStopped = null)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        var segments = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(2)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = true
        });
        var segmenter = new SpeechSegmenter(wav =>
        {
            var filtered = filter is null ? wav : filter(wav);
            if (filtered is not null)
                segments.Writer.TryWrite(filtered);
        }, shorterSegments, liveCaption: stopMicrophone is null);
        var capture = Task.Run(async () =>
        {
            try
            {
                var cancel = Task.Delay(Timeout.Infinite, session.Token);
                var stop = stopMicrophone is null ? cancel : Task.WhenAny(cancel, stopMicrophone);
                await CaptureAsync(loopback: stopMicrophone is null, segmenter.Add, segmenter.Flush,
                    stop, session.Token).ConfigureAwait(false);
                segmenter.Flush();
            }
            finally
            {
                microphoneStopped?.Invoke();
                segments.Writer.TryComplete();
            }
        });

        try
        {
            await foreach (var segment in segments.Reader.ReadAllAsync(token).ConfigureAwait(false))
                await process(segment, token).ConfigureAwait(false);
        }
        finally
        {
            session.Cancel();
            try { await capture.ConfigureAwait(false); }
            catch (OperationCanceledException) when (session.IsCancellationRequested) { }
        }
    }

    private static async Task CaptureAsync(bool loopback, Action<short> sample, Action? gap, Task stop, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            using WasapiCapture capture = loopback ? new WasapiLoopbackCapture() : new WasapiCapture();
            var pcm = new PcmConverter(capture.WaveFormat, sample);
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var gate = new object();
            var lastData = Stopwatch.GetTimestamp();
            var received = false;
            using var watch = CancellationTokenSource.CreateLinkedTokenSource(token);

            capture.DataAvailable += (_, args) =>
            {
                if (args.BytesRecorded == 0 || finished.Task.IsCompleted)
                    return;
                lock (gate)
                {
                    if (gap is not null && received && Stopwatch.GetElapsedTime(lastData).TotalMilliseconds > 420)
                        gap();
                    lastData = Stopwatch.GetTimestamp();
                    received = true;
                    try { pcm.Convert(args.Buffer.AsSpan(0, args.BytesRecorded)); }
                    catch (Exception exception) { finished.TrySetException(exception); }
                }
            };
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            capture.RecordingStopped += (_, args) =>
            {
                if (args.Exception is null)
                    finished.TrySetResult();
                else
                    finished.TrySetException(args.Exception);
                stopped.TrySetResult();
            };

            capture.StartRecording();
            var watchGap = gap is null ? Task.CompletedTask : WatchGapAsync();
            try
            {
                var ended = await Task.WhenAny(finished.Task, stop).ConfigureAwait(false);
                if (ended == stop)
                {
                    try { await stop.ConfigureAwait(false); }
                    catch (TimeoutException) when (!loopback) { }
                }
                else
                {
                    await finished.Task.ConfigureAwait(false);
                    throw new OperationError(UiText.Get("AudioStopped"));
                }
            }
            finally
            {
                watch.Cancel();
                await watchGap.ConfigureAwait(false);
                capture.StopRecording();
                await stopped.Task.ConfigureAwait(false);
            }
            await finished.Task.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            async Task WatchGapAsync()
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(150));
                try
                {
                    while (await timer.WaitForNextTickAsync(watch.Token).ConfigureAwait(false))
                    {
                        lock (gate)
                        {
                            if (!received || Stopwatch.GetElapsedTime(lastData).TotalMilliseconds <= 420)
                                continue;
                            received = false;
                            gap!();
                        }
                    }
                }
                catch (OperationCanceledException) when (watch.IsCancellationRequested) { }
            }
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or OperationError))
        {
            throw new OperationError(loopback ? UiText.Get("LoopbackError")
                : UiText.Get("MicrophoneError"));
        }
    }
}
