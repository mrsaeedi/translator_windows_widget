using System.Net;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using FloatingTranslator;
using FloatingTranslator.Platform;
using FloatingTranslator.Services;
using FloatingTranslator.ViewModels;

internal static class TypingTests
{
    public static Task RunAsync()
        => OnDispatcherAsync(CheckAsync);

    public static Task RunMicrophoneAsync(byte[] wave)
        => OnDispatcherAsync(dispatcher => CheckMicrophoneAsync(dispatcher, wave));

    private static Task OnDispatcherAsync(Func<Dispatcher, Task> check)
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    await check(dispatcher);
                    result.TrySetResult();
                }
                catch (Exception exception) { result.TrySetException(exception); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static async Task CheckAsync(Dispatcher dispatcher)
    {
        var sent = 0;
        var firstInput = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var manualSource = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reversed = new TaskCompletionSource<(string? Text, string? From, string? To)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new Handler(async (request, token) =>
        {
            var current = Interlocked.Increment(ref sent);
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            if (current == 1)
            {
                firstInput.TrySetResult(json.RootElement.GetProperty("q").GetString()!);
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) { canceled.TrySetResult(); throw; }
            }
            if (current == 3)
                reversed.TrySetResult((json.RootElement.GetProperty("q").GetString(),
                    json.RootElement.GetProperty("source").GetString(), json.RootElement.GetProperty("target").GetString()));
            if (current == 4)
                manualSource.TrySetResult(json.RootElement.GetProperty("source").GetString());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":{"translations":[{"translatedText":"ترجمه","detectedSourceLanguage":"en"}]}}""",
                    Encoding.UTF8, "application/json")
            };
        }));
        var settings = new AppSettings();
        settings.Providers["google"].EncryptedKey = Dpapi.Protect("internal-test");
        var client = new ProviderClient(http);
        var model = new TranslatorViewModel(settings, new(client), new(client), new AudioCapture(), new(), dispatcher);
        var output = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.Output) && model.Output == "ترجمه")
                output.TrySetResult();
        };
        try
        {
            model.Input = "q";
            await Task.Delay(70);
            model.Input = "quick";
            Require(await firstInput.Task.WaitAsync(TimeSpan.FromSeconds(5)) == "quick", "The first keystroke bypassed the typing delay.");
            Require(model.TranslatingText && model.Status.Length == 0, "In-flight translation should use the indicator without status text.");
            model.Input = "final";
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await output.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Require(!model.TranslatingText && model.Status.Length == 0, "Completed translation should clear the indicator and status text.");
            Require(model.CanSpeakSource && model.SpeakSourceCommand.CanExecute(null),
                "Detected English input did not enable pronunciation.");
            Require(sent == 2, "Unexpected number of typing requests.");
            model.SwapCommand.Execute(null);
            Require(model.Input == "ترجمه" && model.Source.Code == "fa" && model.Target.Code == "en",
                "Swapping did not move the translation to the source with the reverse direction.");
            Require(await reversed.Task.WaitAsync(TimeSpan.FromSeconds(5)) == ("ترجمه", "fa", "en"),
                "The reverse translation did not use the previous result.");
            var manual = SettingsStore.Copy(settings);
            manual.Source = "en";
            manual.Target = "de";
            model.ApplySettings(manual);
            Require(!model.SourceLanguages.Contains(Languages.Detect), "Automatic detection remained available in manual mode.");
            Require(await manualSource.Task.WaitAsync(TimeSpan.FromSeconds(5)) == "en", "The manual source was not sent to the provider.");
        }
        finally { await model.StopAsync(); }
    }

    private static async Task CheckMicrophoneAsync(Dispatcher dispatcher, byte[] speech)
    {
        using var http = new HttpClient(new Handler((request, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith("/audio/transcriptions")
                ? """{"text":"hello"}"""
                : """{"data":{"translations":[{"translatedText":"سلام","detectedSourceLanguage":"en"}]}}""",
                Encoding.UTF8, "application/json")
        })));
        var settings = new AppSettings();
        settings.Providers["google"].EncryptedKey = Dpapi.Protect("internal-text");
        settings.Providers["groq"].EncryptedKey = Dpapi.Protect("internal-speech");
        var client = new ProviderClient(http);
        var capture = new TestMicrophone(speech);
        var model = new TranslatorViewModel(settings, new(client), new(client), capture, new(), dispatcher);
        var partial = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.Output) && model.Output == "سلام")
                partial.TrySetResult(model.Recording && model.Input == "hello");
            if (args.PropertyName == nameof(model.Busy) && !model.Busy)
                ended.TrySetResult();
        };
        try
        {
            model.MicrophoneCommand.Execute(null);
            Require(await partial.Task.WaitAsync(TimeSpan.FromSeconds(7)), "The mic did not translate before capture stopped.");
            await ended.Task.WaitAsync(TimeSpan.FromSeconds(18));
            Require(capture.IdleElapsed >= TimeSpan.FromSeconds(9.8) && !model.Recording && !model.MicrophoneSession &&
                    model.Status.Length == 0 && model.Output == "سلام سلام" && model.Input == "hello hello",
                $"Automatic microphone stop did not keep the result after the silent interval ({capture.IdleElapsed}).");
        }
        finally { await model.StopAsync(); }
    }

    private sealed class TestMicrophone(byte[] speech) : IAudioCapture
    {
        public TimeSpan IdleElapsed { get; private set; }

        public async Task ListenAsync(Func<byte[], CancellationToken, Task> process, CancellationToken token,
            bool shorterSegments = false, Task? stopMicrophone = null,
            Func<byte[], byte[]?>? filter = null, Action? microphoneStopped = null)
        {
            Require(stopMicrophone is not null, "The mic did not receive an inactivity stop task.");
            await Task.Delay(350, token);
            var candidate = filter!(speech) ?? throw new Exception("Test speech was rejected.");
            await process(candidate, token);
            await Task.Delay(350, token);
            candidate = filter(speech) ?? throw new Exception("Second test clip was rejected.");
            var lastSpeech = Stopwatch.GetTimestamp();
            await process(candidate, token);
            await stopMicrophone!.WaitAsync(token);
            IdleElapsed = Stopwatch.GetElapsedTime(lastSpeech);
            microphoneStopped?.Invoke();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
}
