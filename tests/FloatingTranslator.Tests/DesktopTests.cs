using System.IO;
using System.Media;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using FloatingTranslator;
using FloatingTranslator.Platform;
using FloatingTranslator.Services;
using FloatingTranslator.ViewModels;
using FloatingTranslator.Views;

internal static class DesktopTests
{
    public static Task ClipboardAsync()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(async () =>
            {
                IDataObject? previous = null;
                var testClipboardSet = false;
                var source = new TextBox { Text = "selected rest", Margin = new Thickness(12) };
                var window = new Window
                {
                    Title = "Floating Translator clipboard test",
                    Width = 340, Height = 110, Topmost = true,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = source
                };
                Exception? failure = null;
                try
                {
                    previous = (await DesktopClipboard.SnapshotAsync()).Data;
                    Clipboard.SetText("original clipboard");
                    testClipboardSet = true;
                    window.Show();
                    window.Activate();
                    source.Focus();
                    source.Select(0, 8);
                    await Task.Delay(180);
                    var service = new DesktopClipboard();
                    var selection = await service.SelectionAsync();
                    Ensure(selection.Text == "selected", "Could not read the selected text.");
                    Ensure(Clipboard.GetText() == "original clipboard", "The previous clipboard was not restored after copying.");
                    source.Select(9, 4);
                    try
                    {
                        await service.ReplaceAsync(selection, "ترجمه");
                        throw new Exception("Stale selection was not rejected.");
                    }
                    catch (FloatingTranslator.OperationError) { }
                    Ensure(source.Text == "selected rest", "Stale selection changed the source.");
                    source.Select(0, 8);
                    await service.ReplaceAsync(selection, "ترجمه");
                    Ensure(source.Text == "ترجمه rest", "The active selection did not receive the translation.");
                    Ensure(Clipboard.GetText() == "original clipboard", "The previous clipboard was not restored after pasting.");
                }
                catch (Exception exception) { failure = exception; }
                finally
                {
                    try
                    {
                        window.Close();
                        if (testClipboardSet && Clipboard.GetText() is "original clipboard" or "selected" or "rest" or "ترجمه")
                        {
                            if (previous is null)
                                Clipboard.Clear();
                            else
                                Clipboard.SetDataObject(previous, true);
                        }
                    }
                    catch (Exception exception) { failure ??= exception; }
                    finally
                    {
                        if (failure is null)
                            done.TrySetResult();
                        else
                            done.TrySetException(failure);
                        dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    }
                }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    public static async Task LoopbackAsync()
    {
        using var token = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var captured = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var listening = new AudioCapture().ListenAsync((wave, _) =>
        {
            captured.TrySetResult(wave);
            return Task.CompletedTask;
        }, token.Token);
        try
        {
            await Task.Delay(500, token.Token);
            var samples = new short[2 * PcmConverter.SampleRate];
            for (var index = 0; index < PcmConverter.SampleRate; index++)
                samples[index] = (short)(4500 * Math.Sin(index * Math.Tau * 420 / PcmConverter.SampleRate));
            using var stream = new MemoryStream(PcmConverter.Wav(samples));
            using var player = new SoundPlayer(stream);
            await Task.Run(player.PlaySync, token.Token);
            var finished = await Task.WhenAny(captured.Task, listening).WaitAsync(token.Token);
            await finished;
            Ensure(captured.Task.IsCompletedSuccessfully && captured.Task.Result.Length > 10_000, "No synthetic output reached the WASAPI loopback capture.");
        }
        finally
        {
            await token.CancelAsync();
            try { await listening; }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
    }

    public static Task TranslatorWindowAsync()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            // Load the application's real styles without running its tray and hotkey startup.
            void SkipAppStartup(object? _, DispatcherHookEventArgs args) => args.Operation.Abort();
            dispatcher.Hooks.OperationPosted += SkipAppStartup;
            var application = new App();
            dispatcher.Hooks.OperationPosted -= SkipAppStartup;
            application.InitializeComponent();
            dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    await CheckTranslatorWindowAsync(dispatcher);
                    done.TrySetResult();
                }
                catch (Exception exception) { done.TrySetException(exception); }
                finally { application.Shutdown(); }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static async Task CheckTranslatorWindowAsync(Dispatcher dispatcher)
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new Handler((_, token) => response.Task.WaitAsync(token)));
        var client = new ProviderClient(http);
        var settings = new AppSettings { Target = "en" };
        settings.Providers["google"].EncryptedKey = Dpapi.Protect("desktop-test");
        settings.Providers["groq"].EncryptedKey = Dpapi.Protect("old-speech-test");
        var model = new TranslatorViewModel(settings, new(client), new(client), new AudioCapture(), new(), dispatcher);
        var panel = new TranslatorWindow(model) { AllowClose = true, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        try
        {
            panel.Show();
            await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Ensure(panel.Topmost && !panel.ShowInTaskbar, "Floating mode was not applied on startup.");
            Ensure(panel.Title == "مترجم" && panel.FlowDirection == FlowDirection.RightToLeft,
                "The full window did not default to Persian with a right-to-left layout.");
            Ensure(panel.FontFamily.Source.StartsWith("Vazirmatn,", StringComparison.Ordinal),
                "Vazirmatn was not prioritized in the application font fallback list.");
            var hwnd = new WindowInteropHelper(panel).Handle;
            Ensure(GetWindowRect(hwnd, out var rect), "Could not read the translator window bounds.");
            Ensure(HitTest(hwnd, rect.Left + 5, rect.Top + 5) == 13 &&
                   HitTest(hwnd, rect.Right - 6, rect.Top + 5) == 14 &&
                   HitTest(hwnd, rect.Left + 5, rect.Bottom - 6) == 16 &&
                   HitTest(hwnd, rect.Right - 6, rect.Bottom - 6) == 17,
                "The four corners did not return native resize handles.");

            CheckSettingsTabs(panel, settings, dispatcher);
            bool miniRequestedFromPanel = false;
            panel.MiniRequested += () => miniRequestedFromPanel = true;
            var inputMenu = ((TextBox)panel.FindName("InputBox")).ContextMenu;
            ((MenuItem)inputMenu.Items[inputMenu.Items.Count - 1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Ensure(miniRequestedFromPanel, "The full translator did not offer to open mini mode from its editor.");
            var mini = new MiniTranslatorWindow(model);
            try
            {
                mini.Show();
                mini.Activate();
                await CheckMiniWidthAsync(mini);
                mini.FocusInput();
                model.Input = "Mini text";
                var input = (TextBox)mini.FindName("MiniInput");
                var dotsInMini = (FrameworkElement)mini.FindName("MiniTranslationDots");
                Ensure(dotsInMini.IsVisible && !model.TranslatingText, "Mini progress did not appear during the typing pause.");
                input.Select(0, 0);
                panel.Activate();
                await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Ensure(!mini.IsActive, "The mini window did not deactivate.");
                mini.Activate();
                var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
                input.RaiseEvent(press);
                Ensure(input.SelectedText == "Mini text" && press.Handled,
                    "Returning to the mini editor did not select all text.");
                var nextPress = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
                input.RaiseEvent(nextPress);
                Ensure(!nextPress.Handled, "A click on the focused mini editor prevented normal cursor placement.");
                Click(mini, "MiniClear");
                await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Ensure(model.Input.Length == 0 && !dotsInMini.IsVisible && !((Button)mini.FindName("MiniClear")).IsVisible,
                    "Clearing the mini editor did not clear the text and indicators.");
                var sourceCode = (TextBlock)mini.FindName("MiniSourceCode");
                var targetCode = (TextBlock)mini.FindName("MiniTargetCode");
                Ensure(sourceCode.Text == "auto" && targetCode.Text == "en", "Mini language codes did not use the current languages.");
                var swap = (Button)mini.FindName("MiniSwap");
                Ensure(((TextBlock)swap.Content).RenderTransform is System.Windows.Media.RotateTransform { Angle: 90 },
                    "The mini swap glyph was not vertical.");
                swap.Command.Execute(null);
                Ensure(sourceCode.Text == "en" && targetCode.Text == "fa" && model.Source.Code == "en" && model.Target.Code == "fa",
                    "Mini language swap did not update both the labels and active direction.");
                model.Source = Languages.Detect;
                model.Target = Languages.Target("en");
                bool miniExited = false;
                bool fullRequested = false;
                mini.CollapseRequested += () => miniExited = true;
                mini.ExpandRequested += () => fullRequested = true;
                Ensure(ReferenceEquals(input.ContextMenu, ((Border)mini.FindName("MiniSurface")).ContextMenu),
                    "The mini editor did not share the exit menu.");
                ((MenuItem)input.ContextMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                ((MenuItem)input.ContextMenu.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Ensure(miniExited && fullRequested, "The mini menu did not offer both the floating button and the full window.");
            }
            finally { mini.Close(); }
            var normal = SettingsStore.Copy(settings);
            normal.KeepTranslatorOnTop = false;
            model.ApplySettings(normal);
            Ensure(!panel.Topmost && panel.ShowInTaskbar, "Normal window mode was not applied.");

            var outputLoaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var translationStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(model.TranslatingText) && model.TranslatingText)
                    translationStarted.TrySetResult();
                if (args.PropertyName == nameof(model.Busy) && !model.Busy)
                    outputLoaded.TrySetResult();
            };
            ((TextBox)panel.FindName("InputBox")).Text = "سلام";
            await translationStarted.Task.WaitAsync(TimeSpan.FromSeconds(6));
            var dots = (FrameworkElement)panel.FindName("TranslationDots");
            var status = (TextBlock)panel.FindName("StatusText");
            await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Ensure(dots.IsVisible && !status.IsVisible, "The loading indicator or status text was incorrect during translation.");
            var dot = (System.Windows.Shapes.Ellipse)dots.FindName("DotOne");
            Ensure(!SystemParameters.ClientAreaAnimation || ((System.Windows.Media.TranslateTransform)dot.RenderTransform).HasAnimatedProperties,
                "The moving dots did not animate while translating.");
            response.SetResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":{"translations":[{"translatedText":"Hello and welcome to Floating Translator.","detectedSourceLanguage":"fa"}]}}""",
                    Encoding.UTF8, "application/json")
            });
            await outputLoaded.Task.WaitAsync(TimeSpan.FromSeconds(6));
            await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Ensure(!dots.IsVisible && !status.IsVisible && model.Output.StartsWith("Hello"),
                "The finished translation did not clear the loading indicator.");
            var speak = (Button)panel.FindName("SpeakOutputButton");
            Ensure(speak.IsVisible && speak.IsEnabled, "English output did not enable the playback control.");
            var captured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var cancel = new CancellationTokenSource();
            var listener = new AudioCapture().ListenAsync((_, _) =>
            {
                captured.TrySetResult();
                return Task.CompletedTask;
            }, cancel.Token);
            try
            {
                await Task.Delay(350);
                var button = (IInvokeProvider)new ButtonAutomationPeer(speak).GetPattern(PatternInterface.Invoke)!;
                button.Invoke();
                await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Ensure(model.Status.Length == 0, $"Windows speech failed: {model.Status}");
                await captured.Task.WaitAsync(TimeSpan.FromSeconds(8));
            }
            finally
            {
                await cancel.CancelAsync();
                try { await listener; }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            }

            Click(panel, "ClearInputButton");
            Ensure(model.Input.Length == 0 && model.Output.Length == 0 &&
                   ((TextBox)panel.FindName("InputBox")).Text.Length == 0,
                "The clear button did not reset the source and translation.");
            var english = SettingsStore.Copy(normal);
            english.UiLanguage = "en";
            UiText.Apply(Application.Current.Resources, english.UiLanguage);
            model.ApplySettings(english);
            await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var settingsTip = ((Button)panel.FindName("SettingsButton")).ToolTip;
            var editorMiniItem = (MenuItem)inputMenu.Items[inputMenu.Items.Count - 1];
            Ensure(panel.Title == "Translator" && panel.FlowDirection == FlowDirection.LeftToRight &&
                   (string)settingsTip == "Settings" &&
                   Languages.Target("fr").Name == "French" && model.MicrophoneLabel == "Microphone",
                $"Unexpected English interface: {panel.Title}, {panel.FlowDirection}, {settingsTip}, {Languages.Target("fr").Name}, {model.MicrophoneLabel}.");
            inputMenu.PlacementTarget = (TextBox)panel.FindName("InputBox");
            inputMenu.IsOpen = true;
            await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Ensure((string)editorMiniItem.Header == "Mini mode", $"The open menu still used the old language: {editorMiniItem.Header}.");
            inputMenu.IsOpen = false;
            foreach (string code in new[] { "fr", "de", "es", "it" })
            {
                model.Source = Languages.Source(code);
                model.Target = Languages.Target(code);
                Ensure(model.CanSpeakSource && model.CanSpeakTarget, $"The text-to-speech buttons did not support {code}.");
            }
            model.Target = Languages.Target("fa");
            Ensure(!model.CanSpeakTarget, "Text playback was offered for an unsupported language.");
            var installedVoiceCodes = Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices
                .Select(voice => voice.Language.Split('-', 2)[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Console.WriteLine($"Windows speech voices available: {string.Join(", ", installedVoiceCodes.Order())}");
            var missing = new[] { "fr", "de", "es", "it" }.FirstOrDefault(code => !installedVoiceCodes.Contains(code));
            if (missing is not null)
            {
                model.Source = Languages.Source(missing);
                model.Input = "Voice test";
                model.SpeakSourceCommand.Execute(null);
                Ensure(model.Status == UiText.Format("VoiceMissing", model.Source.Name),
                    "A missing Windows voice did not show localized installation instructions.");
                model.Input = "";
            }
            UiText.Apply(Application.Current.Resources, "fa");
            model.ApplySettings(normal);

            var bubble = new BubbleWindow();
            try
            {
                var exitRequested = false;
                var miniRequested = false;
                bubble.ExitRequested += () => exitRequested = true;
                bubble.MiniRequested += () => miniRequested = true;
                var launcher = (Button)bubble.FindName("Bubble");
                var miniItem = (MenuItem)launcher.ContextMenu.Items[0];
                miniItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Ensure(miniRequested, "The launcher menu did not request mini mode.");
                var exitItem = (MenuItem)launcher.ContextMenu.Items[1];
                Ensure(exitItem.Header is string text && text == "بستن برنامه", "The launcher menu did not offer to close the app.");
                exitItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Ensure(exitRequested, "The launcher menu did not request application exit.");
            }
            finally { bubble.Close(); }
            var hideRequested = false;
            panel.HideRequested += () => hideRequested = true;
            Click(panel, "CloseButton");
            Ensure(hideRequested, "The window close button did not request hiding to the tray.");
        }
        finally
        {
            panel.Close();
            await model.StopAsync();
        }
    }

    private static void CheckSettingsTabs(Window owner, AppSettings settings, Dispatcher dispatcher)
    {
        AppSettings? saved = null;
        Exception? failure = null;
        var dialog = new SettingsWindow(settings, value => saved = value) { Owner = owner };
        dispatcher.BeginInvoke(() =>
        {
            try
            {
                var engines = (ComboBox)dialog.FindName("Profile");
                var key = (PasswordBox)dialog.FindName("ApiKey");
                var cards = (StackPanel)dialog.FindName("TranslationCards");
                var original = (TranslationProfileCard)cards.Children[0];
                var translationTab = (Button)dialog.FindName("TranslationTab");
                var speechTab = (Button)dialog.FindName("SpeechTab");
                var accent = Application.Current.Resources["Accent"];
                Ensure(Equals(translationTab.Background, accent) && !Equals(speechTab.Background, accent),
                    "Opening settings did not highlight the translation tab.");
                var originalKey = (PasswordBox)original.FindName("ApiKey");
                var originalDefault = (RadioButton)original.FindName("DefaultProfile");
                Ensure(((ComboBox)original.FindName("Kind")).SelectedValue as string == "google" &&
                       originalDefault.IsChecked == true,
                    "The translation tab did not migrate the hidden saved key.");
                CheckPasswordField(originalKey, "desktop-test");
                Click(dialog, "AddTranslationProfile");
                var extra = (TranslationProfileCard)cards.Children[1];
                ((ComboBox)extra.FindName("Kind")).SelectedValue = "google";
                ((PasswordBox)extra.FindName("ApiKey")).Password = "second-translation-key";
                ((RadioButton)extra.FindName("DefaultProfile")).IsChecked = true;
                Ensure(originalDefault.IsChecked == false, "Two translation profiles were marked as default.");
                originalKey.Clear();
                Click(dialog, "SpeechTab");
                Ensure(Equals(speechTab.Background, accent) && !Equals(translationTab.Background, accent),
                    "Switching settings tabs did not move the color highlight.");
                Ensure(engines.Items.Count == 3 && (string)engines.SelectedValue == "groq",
                    "The speech tab mixed its settings with translation.");
                CheckPasswordField(key, "old-speech-test");
                engines.SelectedValue = "local";
                Ensure(!key.IsVisible && ((Button)dialog.FindName("DownloadLocalModels")).IsVisible,
                    "Local speech displayed cloud credentials or hid the local setup.");
                engines.SelectedValue = "groq";
                PasteReplacement(key);
                Click(dialog, "TranslationTab");
                Click(dialog, "SpeechTab");
                CheckPasswordField(key, "speech-test");
                Click(dialog, "GeneralTab");
                var interfaceLanguage = (ComboBox)dialog.FindName("InterfaceLanguage");
                Ensure((string)interfaceLanguage.SelectedValue == "fa" && interfaceLanguage.Items.Count == 2,
                    "The settings dialog did not offer Persian and English with Persian selected by default.");
                interfaceLanguage.SelectedValue = "en";
                Ensure(((CheckBox)dialog.FindName("TranslatorOnTop")).IsChecked == true &&
                       ((CheckBox)dialog.FindName("AutoStart")).IsChecked == false,
                    "The saved floating and startup options were not reflected in settings.");
                var speechSpeed = (ComboBox)dialog.FindName("SpeechSpeed");
                Ensure(speechSpeed.Items.Count == 3 && speechSpeed.SelectedIndex == 0, "The three playback speeds were not available.");
                speechSpeed.SelectedIndex = 2;
                Click(dialog, "SaveButton");
                Ensure(saved is not null, "Settings did not save.");
            }
            catch (Exception exception)
            {
                failure = exception;
                dialog.Close();
            }
        });
        dialog.ShowDialog();
        if (failure is not null)
            throw failure;
        Ensure(saved is not null && saved.UiLanguage == "en" && saved.SpeechProvider == "groq" && saved.DefaultTranslationProfile == 1 &&
               saved.SpeechSpeed == PlaybackSpeed.Slower &&
               saved.TranslationProfiles.Count == 2 && !saved.TranslationProfiles[0].Options.HasKey &&
               !saved.Providers["google"].HasKey &&
               Dpapi.Unprotect(saved.TranslationProfiles[1].Options.EncryptedKey) == "second-translation-key" &&
               Dpapi.Unprotect(saved.Providers["groq"].EncryptedKey) == "speech-test",
            "Saving a speech key modified the text service or lost the speech key.");
        var reopened = new SettingsWindow(saved!, _ => { });
        try
        {
            var cards = (StackPanel)reopened.FindName("TranslationCards");
            CheckPasswordField((PasswordBox)((TranslationProfileCard)cards.Children[1]).FindName("ApiKey"), "second-translation-key");
            Click(reopened, "SpeechTab");
            CheckPasswordField((PasswordBox)reopened.FindName("ApiKey"), "speech-test");
        }
        finally { reopened.Close(); }
    }

    private static void CheckPasswordField(PasswordBox box, string expected)
    {
        Ensure(box.Password == expected && box.PasswordChar == '*' && new PasswordBoxAutomationPeer(box).IsPassword(),
            "The saved key did not load into the star-masked password field.");
        box.SelectAll();
        Ensure(!ApplicationCommands.Copy.CanExecute(null, box) && !ApplicationCommands.Cut.CanExecute(null, box),
            "The password field allowed copying or cutting the key.");
    }

    private static void PasteReplacement(PasswordBox box)
    {
        const string replacement = "speech-test";
        var previous = Clipboard.GetDataObject();
        Clipboard.SetText(replacement);
        try
        {
            box.Paste();
            CheckPasswordField(box, replacement);
        }
        finally
        {
            if (Clipboard.GetText() == replacement)
            {
                if (previous is null)
                    Clipboard.Clear();
                else
                    Clipboard.SetDataObject(previous, true);
            }
        }
    }

    private static void Click(Window window, string name) =>
        ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task CheckMiniWidthAsync(MiniTranslatorWindow mini)
    {
        var handle = new WindowInteropHelper(mini).Handle;
        Ensure(GetWindowRect(handle, out var initial), "Could not read the mini window bounds.");
        Ensure(GetCursorPos(out var cursor), "Could not read the cursor position for the mini resize test.");
        try
        {
            await DragEdgeAsync(initial.Right - 4, initial.Top + (initial.Bottom - initial.Top) / 2, -60);
            Ensure(GetWindowRect(handle, out var narrower) && narrower.Left == initial.Left &&
                   narrower.Right < initial.Right - 35, "The right edge did not narrow the mini window.");
            await DragEdgeAsync(narrower.Left + 4, narrower.Top + (narrower.Bottom - narrower.Top) / 2, 35);
            Ensure(GetWindowRect(handle, out var narrowest) && narrowest.Left > narrower.Left + 20 &&
                   Math.Abs(narrowest.Right - narrower.Right) <= 2 && mini.SizeToContent == SizeToContent.Height,
                "The left edge did not resize the mini window with the right edge anchored and automatic height.");
        }
        finally
        {
            mouse_event(4, 0, 0, 0, 0);
            SetCursorPos(cursor.X, cursor.Y);
        }

        static async Task DragEdgeAsync(int x, int y, int change)
        {
            Ensure(SetCursorPos(x, y), "Could not move the cursor to the mini resize edge.");
            mouse_event(2, 0, 0, 0, 0);
            await Task.Delay(130);
            Ensure(SetCursorPos(x + change, y), "Could not drag the mini resize edge.");
            await Task.Delay(130);
            mouse_event(4, 0, 0, 0, 0);
            await Task.Delay(60);
        }
    }

    private static int HitTest(nint handle, int x, int y) =>
        (int)SendMessage(handle, 0x0084, 0, (nint)((x & 0xFFFF) | ((y & 0xFFFF) << 16)));

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint handle, out Rect rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out ScreenPoint point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint x, uint y, uint data, nuint extraInfo);
    [DllImport("user32.dll")] private static extern nint SendMessage(nint handle, uint message, nint wParam, nint lParam);

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
}
