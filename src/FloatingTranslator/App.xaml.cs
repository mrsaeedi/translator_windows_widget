using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using FloatingTranslator.Platform;
using FloatingTranslator.Services;
using FloatingTranslator.ViewModels;
using FloatingTranslator.Views;
using Forms = System.Windows.Forms;
using Icon = System.Drawing.Icon;

namespace FloatingTranslator;

public partial class App : Application
{
    private readonly SettingsStore _store = new();
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        MaxResponseHeadersLength = 32,
        ConnectTimeout = TimeSpan.FromSeconds(8),
        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    }) { MaxResponseContentBufferSize = 2 * 1024 * 1024 };

    private Mutex? _instance;
    private bool _ownsInstance;
    private Hotkeys? _hotkeys;
    private Forms.NotifyIcon? _tray;
    private Icon? _icon;
    private AppSettings _settings = new();
    private TranslatorViewModel _model = null!;
    private TranslatorWindow _panel = null!;
    private BubbleWindow _bubble = null!;
    private MiniTranslatorWindow? _mini;
    private CaptionWindow _caption = null!;
    private SettingsWindow? _settingsWindow;
    private bool _exiting;
    private bool _panelPlaced;
    private bool _captionPlaced;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var user = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        _instance = new Mutex(true, $@"Local\FloatingTranslator-{user}", out _ownsInstance);
        if (!_ownsInstance)
        {
            Shutdown();
            return;
        }

        string? status = null;
        try { _settings = _store.Load(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            status = UiText.Get("SettingsLoadError");
        }

        UiText.Apply(Resources, _settings.UiLanguage);
        ApplyTheme(_settings.Dark);
        var api = new ProviderClient(_http);
        _model = new(_settings, new(api), new(api), new AudioCapture(), new(), Dispatcher);
        _model.LanguageSelectionChanged += SaveLanguageSelection;
        _panel = new(_model);
        _bubble = new() { DataContext = _model };
        _caption = new(_model);
        MainWindow = _panel;
        _panel.SettingsRequested += ShowSettings;
        _panel.CollapseRequested += Collapse;
        _panel.HideRequested += HideToTray;
        _panel.MiniRequested += ShowMini;
        _bubble.ExitRequested += ExitApp;
        _bubble.MiniRequested += ShowMini;
        _panel.ClipboardRequested += () => TranslateClipboard(false);
        _bubble.OpenRequested += () =>
        {
            _panelPlaced = false;
            ShowPanel();
        };
        _model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(_model.Live))
                UpdateCaption();
            if (args.PropertyName == nameof(_model.LiveStatus) && !_model.Live && _model.LiveStatus.Length != 0)
                ShowPanel(focusInput: false);
        };

        _hotkeys = new();
        _hotkeys.Pressed += HandleShortcut;
        var hotkeyStatus = _hotkeys.Configure(_settings, startup: true);
        _model.Status = status ?? hotkeyStatus ?? "";
        InstallTray();
        if (e.Args.Contains("--open"))
            ShowPanel();
        else
        {
            _bubble.Show();
            WindowPlacement.NearCursor(_bubble, WindowPlacement.Placement.Bubble);
        }
    }

    private void InstallTray()
    {
        using var iconStream = GetResourceStream(new Uri("Assets/Translator.ico", UriKind.Relative))!.Stream;
        using var resourceIcon = new Icon(iconStream);
        _icon = (Icon)resourceIcon.Clone();
        _tray = new Forms.NotifyIcon { Icon = _icon, Visible = true };
        _tray.DoubleClick += (_, _) => ShowPanel();
        UpdateTrayMenu();
    }

    private void UpdateTrayMenu()
    {
        var oldMenu = _tray!.ContextMenuStrip;
        var menu = new Forms.ContextMenuStrip
        {
            RightToLeft = UiText.Current.Language == "en" ? Forms.RightToLeft.No : Forms.RightToLeft.Yes
        };
        menu.Items.Add(UiText.Get("OpenTranslator"), null, (_, _) => ShowPanel());
        menu.Items.Add(UiText.Get("TranslateClipboard"), null, (_, _) => TranslateClipboard(false));
        var live = menu.Items.Add(UiText.Get("LiveSubtitles"), null, (_, _) => ToggleLive());
        menu.Opening += (_, _) => live.Text = _model.LiveLabel;
        menu.Items.Add(UiText.Get("Settings"), null, (_, _) => ShowSettings());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(UiText.Get("Exit"), null, (_, _) => ExitApp());
        _tray.Text = UiText.Get("Title");
        _tray.ContextMenuStrip = menu;
        oldMenu?.Dispose();
    }

    private void HandleShortcut(Shortcut shortcut)
    {
        if (_settingsWindow is not null || _exiting)
            return;
        switch (shortcut)
        {
            case Shortcut.Open:
                if (_panel.IsActive || _mini?.IsActive == true) Collapse();
                else ShowPanel();
                break;
            case Shortcut.Selection: TranslateClipboard(true); break;
            case Shortcut.Clipboard: TranslateClipboard(false); break;
            case Shortcut.Live: ToggleLive(); break;
        }
    }

    private void ShowPanel(bool focusInput = true)
    {
        if (_exiting)
            return;
        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }
        _bubble.Hide();
        _mini?.Hide();
        if (_panel.WindowState == WindowState.Minimized)
            _panel.WindowState = WindowState.Normal;
        _panel.Show();
        if (!_panelPlaced)
        {
            WindowPlacement.NearCursor(_panel, WindowPlacement.Placement.Panel);
            _panelPlaced = true;
        }
        _panel.Activate();
        if (focusInput)
            _panel.FocusInput();
    }

    private void Collapse()
    {
        if (_exiting || _settingsWindow is not null)
            return;
        bool firstBubble = !_bubble.IsLoaded;
        _panel.Hide();
        _mini?.Hide();
        _bubble.Show();
        if (firstBubble)
            WindowPlacement.NearCursor(_bubble, WindowPlacement.Placement.Bubble);
    }

    private void HideToTray()
    {
        if (_exiting || _settingsWindow is not null)
            return;
        _panel.Hide();
        _mini?.Hide();
        _bubble.Hide();
    }

    private void ShowMini()
    {
        if (_exiting || _settingsWindow is not null)
            return;
        var firstShow = _mini is null;
        if (_mini is null)
        {
            _mini = new MiniTranslatorWindow(_model);
            _mini.CollapseRequested += Collapse;
            _mini.ExpandRequested += () => ShowPanel();
            _mini.Closed += (_, _) =>
            {
                _mini = null;
                Collapse();
            };
            _mini.SizeChanged += (_, _) =>
            {
                if (_mini is { } mini)
                    Dispatcher.BeginInvoke(() => WindowPlacement.FitCaption(mini));
            };
        }
        _bubble.Hide();
        _panel.Hide();
        _mini.Show();
        if (firstShow)
            WindowPlacement.NearCursor(_mini, WindowPlacement.Placement.Panel);
        _mini.Activate();
        _mini.FocusInput();
    }

    private void TranslateClipboard(bool selected)
    {
        if (!_exiting && _settingsWindow is null)
            _model.TranslateClipboard(selected, () => ShowPanel(focusInput: false));
    }

    private void ToggleLive()
    {
        if (_exiting || _settingsWindow is not null)
            return;
        _model.ToggleLive();
    }

    private void UpdateCaption()
    {
        if (_model.Live)
        {
            _caption.Show();
            if (!_captionPlaced)
            {
                WindowPlacement.NearCursor(_caption, WindowPlacement.Placement.Caption);
                _captionPlaced = true;
            }
        }
        else
        {
            _caption.Hide();
            if (_model.LiveStatus.Length != 0)
                ShowPanel(focusInput: false);
        }
    }

    private void ShowSettings()
    {
        if (_exiting)
            return;
        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }
        ShowPanel(focusInput: false);
        var settings = new SettingsWindow(_settings, ApplySettings) { Owner = _panel, Topmost = _panel.Topmost };
        _settingsWindow = settings;
        try { settings.ShowDialog(); }
        finally { _settingsWindow = null; }
    }

    private void ApplySettings(AppSettings settings)
    {
        _hotkeys!.Configure(settings);
        string? oldStartup = null;
        bool startupChanged = false;
        try
        {
            oldStartup = StartupRegistration.Read();
            string? newStartup = settings.StartWithWindows ? StartupRegistration.Command : null;
            startupChanged = oldStartup != newStartup;
            if (startupChanged)
                StartupRegistration.Write(newStartup);
            _store.Save(settings);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            string? restoration = null;
            if (startupChanged)
            {
                try { StartupRegistration.Write(oldStartup); }
                catch { restoration = UiText.Get("CheckAutoStart"); }
            }
            _hotkeys.Configure(_settings, startup: true);
            throw new OperationError(UiText.Get("SettingsSaveError") + restoration);
        }
        bool languageChanged = _settings.UiLanguage != settings.UiLanguage;
        _settings = settings;
        if (languageChanged)
        {
            UiText.Apply(Resources, settings.UiLanguage);
            UpdateTrayMenu();
        }
        ApplyTheme(settings.Dark);
        _model.ApplySettings(settings);
    }

    private void SaveLanguageSelection(Language source, Language target)
    {
        var draft = SettingsStore.Copy(_settings);
        draft.RememberLanguages(source, target);
        try { _store.Save(draft); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _model.Status = UiText.Get("LanguageSaveError");
            return;
        }
        // The view model shares this settings instance until the settings dialog applies a new one.
        _settings.RememberLanguages(source, target);
    }

    private void ApplyTheme(bool dark)
    {
        foreach (var (name, night, day) in new (string, string, string)[]
        {
            ("Shell", "#121B23", "#F2F6F7"), ("Panel", "#1C2934", "#FFFFFF"),
            ("Field", "#15212B", "#F9FBFB"), ("Line", "#364957", "#C5D4D9"),
            ("Ink", "#EFF7FA", "#142C36"), ("Muted", "#A8BCC7", "#4B6570"),
            ("Accent", "#80E1C5", "#0B705E"), ("AccentInk", "#082C24", "#FFFFFF"),
            ("Hover", "#2B3D49", "#DEECEE")
        })
            Resources[name] = new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString(dark ? night : day));
    }

    private async void ExitApp()
    {
        if (_exiting)
            return;
        _exiting = true;
        _hotkeys?.Dispose();
        _hotkeys = null;
        if (_tray is not null)
            _tray.Visible = false;
        _panel.AllowClose = true;
        await _model.StopAsync();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exiting = true;
        _hotkeys?.Dispose();
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.ContextMenuStrip?.Dispose();
            _tray.Dispose();
        }
        _icon?.Dispose();
        _http.Dispose();
        if (_ownsInstance)
            _instance?.ReleaseMutex();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
