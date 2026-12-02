using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using System.Windows.Input;
using System.Windows.Threading;
using FloatingTranslator.Platform;
using FloatingTranslator.Services;

namespace FloatingTranslator.ViewModels;

public sealed class TranslatorViewModel : INotifyPropertyChanged
{
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(450);
    private static string RecordingStatus => UiText.Get("Recording");
    private readonly TranslationService _translation;
    private readonly TranscriptionService _speech;
    private readonly IAudioCapture _audio;
    private readonly DesktopClipboard _clipboard;
    private readonly Dispatcher _dispatcher;
    private readonly TextSpeech _textSpeech = new();
    private AppSettings _settings;
    private CancellationTokenSource? _work;
    private CancellationTokenSource? _liveWork;
    private CancellationTokenSource? _typingDelay;
    private Task? _currentTask;
    private Task? _liveTask;
    private Task? _clipboardTask;
    private Task? _typingTask;
    private TaskCompletionSource? _stopMic;
    private bool _recording;
    private bool _clipboardAction;
    private bool _translatingText;
    private bool _stopping;
    private string _input = "";
    private string _output = "";
    private string _status = "";
    private string _liveStatus = "";
    private string _liveDiagnostic = "";
    private string _caption = "";
    private string? _detectedLanguage;
    private Language _source;
    private Language _target;
    private ExternalSelection? _selection;
    private int _revision;

    public TranslatorViewModel(AppSettings settings, TranslationService translation, TranscriptionService speech,
        IAudioCapture audio, DesktopClipboard clipboard, Dispatcher dispatcher)
    {
        _settings = settings;
        _source = settings.SelectedSource;
        _target = Languages.Target(settings.Target);
        _translation = translation;
        _speech = speech;
        _audio = audio;
        _clipboard = clipboard;
        _dispatcher = dispatcher;

        TranslateCommand = new(() => Start(TranslateAsync), () => !Busy && !string.IsNullOrWhiteSpace(Input));
        CancelCommand = new(() => _work?.Cancel(), () => Busy);
        CopyCommand = new(() => _clipboardTask = ClipboardActionAsync(async () =>
        {
            await _clipboard.CopyAsync(Output);
            Status = UiText.Get("Copied");
        }), CanUseOutput);
        ReplaceCommand = new(() => _clipboardTask = ClipboardActionAsync(ReplaceAsync), () => CanUseOutput() && HasExternalSelection);
        SpeakSourceCommand = new(() => Speak(Input, SourceSpeechLanguage, output: false),
            () => CanSpeakSource && !string.IsNullOrWhiteSpace(Input) && !Recording);
        SpeakOutputCommand = new(() => Speak(Output, TextSpeech.SupportedLanguage(Target.Code), output: true),
            () => CanSpeakTarget && CanUseOutput());
        SwapCommand = new(Swap, () => (!Busy || TranslatingText) && !MicrophoneSession && !_clipboardAction);
        MicrophoneCommand = new(ToggleMicrophone, () => _recording || (!Busy && !Live));
        LiveCommand = new(ToggleLive, () => Live || !Busy);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<Language, Language>? LanguageSelectionChanged;
    public Command TranslateCommand { get; }
    public Command CancelCommand { get; }
    public Command CopyCommand { get; }
    public Command ReplaceCommand { get; }
    public Command SpeakSourceCommand { get; }
    public Command SpeakOutputCommand { get; }
    public Command SwapCommand { get; }
    public Command MicrophoneCommand { get; }
    public Command LiveCommand { get; }
    public Language[] SourceLanguages => _settings.Source == Languages.Detect.Code ? Languages.Sources : Languages.Targets;
    public Language[] TargetLanguages => Languages.Targets;
    public double TextSize => _settings.FontSize;
    public double OverlayOpacity => _settings.Opacity;
    public bool KeepTranslatorOnTop => _settings.KeepTranslatorOnTop;
    public bool ShowTranslatorInTaskbar => !KeepTranslatorOnTop;
    public bool TranslatingText => _translatingText;
    public bool TextTranslationPending => !string.IsNullOrWhiteSpace(Input) && (_typingDelay is not null || TranslatingText);
    public bool Recording => _recording;
    public bool MicrophoneSession => _stopMic is not null;
    public bool Busy => _work is not null;
    public bool Live => _liveWork is not null;
    public string MicrophoneLabel => _recording ? UiText.Get("StopRecording") : UiText.Get("Microphone");
    public string LiveLabel => Live ? UiText.Get("StopSubtitles") : UiText.Get("LiveSubtitles");
    public bool HasExternalSelection => _selection is not null;
    private Language? SourceSpeechLanguage => TextSpeech.SupportedLanguage(Source == Languages.Detect ? _detectedLanguage : Source.Code);
    public bool CanSpeakSource => SourceSpeechLanguage is not null;
    public bool CanSpeakTarget => TextSpeech.SupportedLanguage(Target.Code) is not null;

    public string Input
    {
        get => _input;
        set => SetInput(value, autoTranslate: true);
    }

    public string Output { get => _output; private set => Set(ref _output, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public string LiveStatus { get => _liveStatus; private set => Set(ref _liveStatus, value); }
    public string LiveDiagnostic { get => _liveDiagnostic; private set => Set(ref _liveDiagnostic, value); }
    public string Caption { get => _caption; private set => Set(ref _caption, value); }

    public Language Source
    {
        get => _source;
        set
        {
            if (value is not null && Set(ref _source, value))
            {
                InvalidateResult();
                LanguageSelectionChanged?.Invoke(Source, Target);
                QueueTranslation();
            }
        }
    }

    public Language Target
    {
        get => _target;
        set
        {
            if (value is not null && Set(ref _target, value))
            {
                Changed(nameof(CanSpeakTarget));
                InvalidateResult();
                LanguageSelectionChanged?.Invoke(Source, Target);
                QueueTranslation();
            }
        }
    }

    public void ApplySettings(AppSettings settings)
    {
        var old = _settings;
        _settings = settings;
        var modeChanged = (old.Source == Languages.Detect.Code) != (settings.Source == Languages.Detect.Code);
        var sourceChanged = _source != settings.SelectedSource;
        var targetChanged = _target != Languages.Target(settings.Target);
        _source = settings.SelectedSource;
        _target = Languages.Target(settings.Target);
        if (modeChanged)
            Changed(nameof(SourceLanguages));
        if (modeChanged || sourceChanged)
            Changed(nameof(Source));
        if (targetChanged)
        {
            Changed(nameof(Target));
            Changed(nameof(CanSpeakTarget));
        }
        var (oldKind, oldProfile) = old.ActiveTranslation;
        var (newKind, newProfile) = settings.ActiveTranslation;
        if (sourceChanged || targetChanged || oldKind != newKind || oldProfile.BaseUrl != newProfile.BaseUrl ||
            oldProfile.Model != newProfile.Model || oldProfile.Region != newProfile.Region || oldProfile.EncryptedKey != newProfile.EncryptedKey)
        {
            InvalidateResult();
            QueueTranslation();
        }
        Changed(nameof(TextSize));
        Changed(nameof(OverlayOpacity));
        Changed(nameof(KeepTranslatorOnTop));
        Changed(nameof(ShowTranslatorInTaskbar));
        if (old.UiLanguage != settings.UiLanguage)
        {
            Changed(nameof(MicrophoneLabel));
            Changed(nameof(LiveLabel));
            Status = Recording ? RecordingStatus : "";
            LiveStatus = Live ? UiText.Get("WaitingAudio") : "";
            LiveDiagnostic = "";
        }
    }

    public async void TranslateClipboard(bool selected, Action show)
    {
        if (_stopping || _clipboardAction || (Busy && !_translatingText))
            return;
        _typingDelay?.Cancel();
        if (_translatingText)
        {
            _work?.Cancel();
            if (_currentTask is not null)
                await _currentTask;
        }
        Start(async token =>
        {
            try
            {
                var selection = selected ? await _clipboard.SelectionAsync() : null;
                var text = selection?.Text ?? await _clipboard.ReadAsync();
                token.ThrowIfCancellationRequested();
                SetInput(text, autoTranslate: false);
                _selection = selection;
                Changed(nameof(HasExternalSelection));
            }
            finally { show(); }
            await TranslateAsync(token);
        });
    }

    public async Task StopAsync()
    {
        _stopping = true;
        _typingDelay?.Cancel();
        _work?.Cancel();
        _liveWork?.Cancel();
        await Task.WhenAll(_currentTask ?? Task.CompletedTask, _liveTask ?? Task.CompletedTask,
            _clipboardTask ?? Task.CompletedTask, _typingTask ?? Task.CompletedTask);
        _speech.Dispose();
        _textSpeech.Dispose();
    }

    private void Start(Func<CancellationToken, Task> work)
    {
        if (_stopping || Busy || _clipboardAction)
            return;
        _typingDelay?.Cancel();
        _currentTask = RunWorkAsync(work);
    }

    private void SetInput(string value, bool autoTranslate)
    {
        if (!Set(ref _input, value, nameof(Input)))
            return;
        _selection = null;
        Changed(nameof(HasExternalSelection));
        InvalidateResult();
        if (autoTranslate)
            QueueTranslation();
        else
            _typingDelay?.Cancel();
    }

    private void QueueTranslation()
    {
        _typingDelay?.Cancel();
        if (_translatingText)
            _work?.Cancel();
        if (_stopping || string.IsNullOrWhiteSpace(Input))
            return;
        var delay = new CancellationTokenSource();
        _typingDelay = delay;
        Changed(nameof(TextTranslationPending));
        _typingTask = TranslateAfterPauseAsync(delay);
    }

    private async Task TranslateAfterPauseAsync(CancellationTokenSource delay)
    {
        try
        {
            await Task.Delay(TypingPause, delay.Token);
            if (_currentTask is not null)
                await _currentTask;
            if (_clipboardTask is not null)
                await _clipboardTask;
            delay.Token.ThrowIfCancellationRequested();
            Start(TranslateAsync);
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested) { }
        finally
        {
            if (_typingDelay == delay)
            {
                _typingDelay = null;
                Changed(nameof(TextTranslationPending));
            }
            delay.Dispose();
        }
    }

    private async Task RunWorkAsync(Func<CancellationToken, Task> work)
    {
        using var session = new CancellationTokenSource();
        _work = session;
        Changed(nameof(Busy));
        try { await work(session.Token); }
        catch (OperationCanceledException) when (session.IsCancellationRequested)
        {
            if (Status.Length != 0)
                Status = UiText.Get("Canceled");
        }
        catch (Exception exception) { Status = ErrorMessage(exception); }
        finally
        {
            _work = null;
            Changed(nameof(Busy));
        }
    }

    private async Task TranslateAsync(CancellationToken token)
    {
        var revision = _revision;
        Output = "";
        Status = "";
        Set(ref _translatingText, true, nameof(TranslatingText));
        Changed(nameof(TextTranslationPending));
        try
        {
            var result = await _translation.TranslateAsync(Input, Source, Target, _settings, token);
            token.ThrowIfCancellationRequested();
            if (revision != _revision)
                return;
            Output = result.Text;
            _detectedLanguage = result.DetectedLanguage;
            Changed(nameof(CanSpeakSource));
        }
        finally
        {
            Set(ref _translatingText, false, nameof(TranslatingText));
            Changed(nameof(TextTranslationPending));
        }
    }

    private void ToggleMicrophone()
    {
        if (_stopMic is not null)
        {
            _stopMic?.TrySetResult();
            return;
        }

        Start(async token =>
        {
            var settings = _settings;
            var source = Source;
            var target = Target;
            _speech.Validate(settings);
            if (source.Code != target.Code)
                _translation.Validate(settings);
            _stopMic = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Changed(nameof(MicrophoneSession));
            SetInput("", autoTranslate: false);
            SetRecording(true);
            Status = RecordingStatus;
            try
            {
                await CaptionPipelineAsync(settings, source, target, token, _stopMic.Task);
                Status = "";
            }
            finally
            {
                _stopMic = null;
                Changed(nameof(MicrophoneSession));
                SetRecording(false);
            }
        });
    }

    private void SetRecording(bool recording)
    {
        if (Set(ref _recording, recording, nameof(Recording)))
            Changed(nameof(MicrophoneLabel));
    }

    public void ToggleLive()
    {
        if (_stopping)
            return;
        if (_liveWork is not null)
            _liveWork.Cancel();
        else if (!Busy)
            _liveTask = RunLiveAsync();
    }

    private async Task RunLiveAsync()
    {
        var settings = _settings;
        var source = Source;
        var target = Target;
        using var session = new CancellationTokenSource();
        var token = session.Token;
        var started = false;
        try
        {
            _speech.Validate(settings);
            if (source.Code != target.Code)
                _translation.Validate(settings);
            _liveWork = session;
            started = true;
            LiveStatus = UiText.Get("WaitingAudio");
            LiveDiagnostic = $"{TranscriptionService.Name(settings)}  /  {TranslationService.Name(settings)}";
            Caption = "";
            Changed(nameof(Live));
            Changed(nameof(LiveLabel));
            await CaptionPipelineAsync(settings, source, target, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { LiveStatus = ""; }
        catch (Exception exception)
        {
            LiveStatus = ErrorMessage(exception);
            Status = LiveStatus;
        }
        finally
        {
            _liveWork = null;
            if (started)
            {
                Changed(nameof(Live));
                Changed(nameof(LiveLabel));
            }
        }
    }

    private async Task CaptionPipelineAsync(AppSettings settings, Language source, Language target,
        CancellationToken token, Task? stopMicrophone = null)
    {
        using var pipeline = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var idle = stopMicrophone is null ? null : new CancellationTokenSource();
        var work = pipeline.Token;
        var microphone = stopMicrophone is not null;
        var transcripts = Channel.CreateBounded<(string Text, long SpeechMs)>(new BoundedChannelOptions(microphone ? 6 : 2)
        {
            SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest
        });
        var translationName = TranslationService.Name(settings);
        var recording = Task.Run(CaptureTranscriptsAsync, CancellationToken.None);
        try
        {
            var failures = 0;
            await foreach (var (text, speechMs) in transcripts.Reader.ReadAllAsync(work))
            {
                var started = Stopwatch.GetTimestamp();
                TranslationResult result;
                try
                {
                    result = await _translation.TranslateAsync(text, source, target, settings, work, liveCaption: !microphone);
                    failures = 0;
                }
                catch (OperationError error) when (error.HttpStatus == HttpStatusCode.ServiceUnavailable && ++failures < 3)
                {
                    ShowProgress(error.Message);
                    continue;
                }
                work.ThrowIfCancellationRequested();
                var textMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (microphone)
                {
                    Output = AppendSegment(Output, result.Text);
                    _detectedLanguage = result.DetectedLanguage;
                    Changed(nameof(CanSpeakSource));
                    if (Recording)
                        Status = RecordingStatus;
                }
                else
                {
                    if (!Set(ref _caption, result.Text, nameof(Caption)))
                        Changed(nameof(Caption));
                    LiveDiagnostic = $"{TranscriptionService.Name(settings)} {speechMs} ms  /  {translationName} {textMs} ms";
                }
            }
        }
        finally
        {
            await pipeline.CancelAsync();
            await recording;
        }

        async Task CaptureTranscriptsAsync()
        {
            var failures = 0;
            var local = settings.SpeechProvider == "local";
            try
            {
                using var activity = SpeechActivity.Open(local);
                Task? endCapture = null;
                if (idle is not null)
                {
                    idle.CancelAfter(TimeSpan.FromSeconds(10));
                    endCapture = Task.WhenAny(stopMicrophone!, Task.Delay(Timeout.Infinite, idle.Token));
                }
                await _audio.ListenAsync(async (wave, cancellation) =>
                {
                    var started = Stopwatch.GetTimestamp();
                    string text;
                    try
                    {
                        text = await _speech.TranscribeAsync(wave, source, settings, cancellation).ConfigureAwait(false);
                        failures = 0;
                    }
                    catch (OperationError error) when (error.HttpStatus == HttpStatusCode.ServiceUnavailable && ++failures < 3)
                    {
                        await _dispatcher.InvokeAsync(() => ShowProgress(error.Message), DispatcherPriority.Background, cancellation);
                        return;
                    }
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        if (microphone)
                            await _dispatcher.InvokeAsync(() => Set(ref _input, AppendSegment(Input, text), nameof(Input)),
                                DispatcherPriority.Background, cancellation);
                        transcripts.Writer.TryWrite((text, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds));
                    }
                }, work, shorterSegments: local && settings.Providers["local"].Model != LocalSpeechModels.SmallModel,
                    stopMicrophone: endCapture, filter: Filter,
                    microphoneStopped: microphone ? RecordingStopped : null).ConfigureAwait(false);
                transcripts.Writer.TryComplete();

                byte[]? Filter(byte[] wave)
                {
                    var speech = activity is null ? wave : activity.Filter(wave);
                    if (speech is not null && idle is { IsCancellationRequested: false })
                        idle.CancelAfter(TimeSpan.FromSeconds(10));
                    return speech;
                }
            }
            catch (Exception exception) { transcripts.Writer.TryComplete(exception); }
        }

        void ShowProgress(string message)
        {
            if (microphone)
                Status = message;
            else
                LiveDiagnostic = message;
        }

        void RecordingStopped()
        {
            idle!.CancelAfter(Timeout.Infinite);
            _dispatcher.BeginInvoke(() =>
            {
                if (_stopMic?.Task == stopMicrophone)
                {
                    SetRecording(false);
                    if (Status == RecordingStatus)
                        Status = "";
                }
            });
        }
    }

    private static string AppendSegment(string text, string next)
    {
        next = next.Trim();
        var combined = text.Length == 0 ? next : $"{text} {next}";
        return combined.Length <= TranslationService.MaxCharacters ? combined : combined[^TranslationService.MaxCharacters..];
    }

    private bool CanUseOutput() => !Busy && !_clipboardAction && Output.Length != 0;

    private async void Speak(string text, Language? language, bool output)
    {
        if (_stopping || language is null)
            return;
        try { await _textSpeech.SpeakAsync(text, language, output, _settings.SpeechSpeed); }
        catch (Exception exception)
        {
            if (!_stopping)
                Status = ErrorMessage(exception);
        }
    }

    private async Task ClipboardActionAsync(Func<Task> action)
    {
        _clipboardAction = true;
        CommandManager.InvalidateRequerySuggested();
        try { await action(); }
        catch (Exception exception) { Status = ErrorMessage(exception); }
        finally
        {
            _clipboardAction = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task ReplaceAsync()
    {
        if (_selection is not { } selection)
            return;
        await _clipboard.ReplaceAsync(selection, Output);
        _selection = null;
        Changed(nameof(HasExternalSelection));
        Status = UiText.Get("Replaced");
    }

    private void Swap()
    {
        var oldTarget = Target;
        var translated = Output;
        var detected = _detectedLanguage;
        var newTarget = Source;
        if (newTarget == Languages.Detect)
        {
            var prefix = detected?.Split('-')[0];
            var detectedSource = Languages.Targets.FirstOrDefault(language => string.Equals(language.Code, detected, StringComparison.OrdinalIgnoreCase)) ??
                Languages.Targets.FirstOrDefault(language => string.Equals(language.Code, prefix, StringComparison.OrdinalIgnoreCase));
            newTarget = detectedSource is not null && detectedSource != oldTarget
                ? detectedSource : Languages.Target(oldTarget.Code == "fa" ? "en" : "fa");
        }
        Set(ref _source, oldTarget, nameof(Source));
        if (Set(ref _target, newTarget, nameof(Target)))
            Changed(nameof(CanSpeakTarget));
        if (translated.Length != 0 && translated != Input)
            SetInput(translated, autoTranslate: false);
        else
            InvalidateResult();
        LanguageSelectionChanged?.Invoke(Source, Target);
        QueueTranslation();
    }

    private void InvalidateResult()
    {
        _revision++;
        _detectedLanguage = null;
        Changed(nameof(CanSpeakSource));
        Output = "";
        Status = "";
    }

    private static string ErrorMessage(Exception error) => error is OperationError known ? known.Message : UiText.Get("GenericError");

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        Changed(name);
        return true;
    }

    private void Changed([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new(name));
        CommandManager.InvalidateRequerySuggested();
    }
}

public sealed class Command(Action execute, Func<bool>? enabled = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }
    public bool CanExecute(object? parameter) => enabled?.Invoke() ?? true;
    public void Execute(object? parameter) => execute();
}
