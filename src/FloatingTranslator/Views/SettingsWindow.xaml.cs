using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FloatingTranslator.Platform;
using FloatingTranslator.Services;

namespace FloatingTranslator.Views;

public partial class SettingsWindow : Window
{
    private enum Section { General, Translation, Speech }
    private sealed record Provider(string Id)
    {
        public string Name => Id switch
        {
            "local" => UiText.Get("LocalWhisper"),
            "whisper" => UiText.Get("RemoteWhisper"),
            _ => "Groq"
        };
    }
    private static readonly Provider[] Providers =
    [
        new("local"), new("whisper"), new("groq")
    ];
    private readonly AppSettings _draft;
    private readonly Action<AppSettings> _apply;
    private Section _section;
    private string? _profile;
    private bool _loadingProviders;
    private readonly SecretEntry _speechKey;
    private CancellationTokenSource? _modelDownload;

    public SettingsWindow(AppSettings original, Action<AppSettings> apply)
    {
        _draft = SettingsStore.Copy(original);
        _apply = apply;
        InitializeComponent();
        _speechKey = new(ApiKey);
        _draft.PrepareTranslationProfiles();
        foreach (var profile in _draft.TranslationProfiles)
            AddTranslationCard(profile);
        ((TranslationProfileCard)TranslationCards.Children[_draft.DefaultTranslationProfile]).DefaultProfile.IsChecked = true;
        RefreshTranslationCards();
        DataContext = new { Languages = Languages.Targets };
        Profile.DisplayMemberPath = nameof(Provider.Name);
        Profile.SelectedValuePath = nameof(Provider.Id);
        InterfaceLanguage.SelectedValue = _draft.UiLanguage;
        AutoDetectSource.IsChecked = _draft.Source == Languages.Detect.Code;
        DefaultSource.SelectedValue = AutoDetectSource.IsChecked == true ? _draft.ManualSource : _draft.Source;
        DefaultTarget.SelectedValue = _draft.Target;
        DarkTheme.IsChecked = _draft.Dark;
        TranslatorOnTop.IsChecked = _draft.KeepTranslatorOnTop;
        AutoStart.IsChecked = _draft.StartWithWindows;
        SpeechSpeed.SelectedIndex = (int)_draft.SpeechSpeed;
        TextSize.Value = _draft.FontSize;
        OverlayOpacity.Value = Math.Round(_draft.Opacity * 100);
        OpenShortcut.Text = _draft.OpenHotkey;
        SelectionShortcut.Text = _draft.SelectionHotkey;
        ClipboardShortcut.Text = _draft.ClipboardHotkey;
        LiveShortcut.Text = _draft.LiveHotkey;
        SwitchSection(Section.Translation);
        Closed += (_, _) => _modelDownload?.Cancel();
    }

    private void ProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingProviders || Profile.SelectedItem is not Provider selected || selected.Id == _profile)
            return;
        try { StageProfile(); }
        catch (CryptographicException)
        {
            Error.Text = UiText.Get("EncryptError");
            Profile.SelectedValue = _profile;
            return;
        }
        _draft.SpeechProvider = selected.Id;
        LoadProfile(selected);
    }

    private void LoadProfile(Provider provider)
    {
        _profile = provider.Id;
        var options = _draft.Providers[provider.Id];
        BaseUrl.Text = options.BaseUrl;
        Model.Text = options.Model;
        _speechKey.Load(options);
        ApiKeyLabel.Text = $"{UiText.Get("ApiKey")} · {provider.Name}";
        GroqSetup.Visibility = _profile == "groq" ? Visibility.Visible : Visibility.Collapsed;
        var local = _profile == "local";
        EndpointField.Visibility = ModelField.Visibility = KeyField.Visibility = local ? Visibility.Collapsed : Visibility.Visible;
        LocalSetup.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
        if (local)
        {
            LocalModel.SelectedIndex = options.Model == LocalSpeechModels.SmallModel ? 1 : 0;
            RefreshLocalState();
        }
    }

    private void StageProfile()
    {
        if (_profile is null or "local")
            return;
        var options = _draft.Providers[_profile];
        options.BaseUrl = BaseUrl.Text.Trim();
        options.Model = Model.Text.Trim();
        _speechKey.Save(options);
    }

    private void ShowTranslation(object sender, RoutedEventArgs e) => SwitchSection(Section.Translation);
    private void ShowSpeech(object sender, RoutedEventArgs e) => SwitchSection(Section.Speech);
    private void ShowGeneral(object sender, RoutedEventArgs e) => SwitchSection(Section.General);
    private void CloseSettings(object sender, RoutedEventArgs e) => DialogResult = false;

    private TranslationProfileCard AddTranslationCard(TranslationProfile profile)
    {
        var card = new TranslationProfileCard(profile);
        card.RemoveRequested += RemoveTranslationCard;
        card.DefaultProfile.Checked += (_, _) =>
        {
            foreach (TranslationProfileCard other in TranslationCards.Children)
                if (other != card)
                    other.DefaultProfile.IsChecked = false;
        };
        TranslationCards.Children.Add(card);
        return card;
    }

    private void AddTranslation(object sender, RoutedEventArgs e)
    {
        const string kind = "compatible";
        var card = AddTranslationCard(new() { Kind = kind, Options = AppSettings.DefaultProviders()[kind] });
        RefreshTranslationCards();
        card.Kind.Focus();
        Dispatcher.BeginInvoke(() => card.BringIntoView());
    }

    private void RemoveTranslationCard(TranslationProfileCard card)
    {
        if (TranslationCards.Children.Count <= 1)
            return;
        var wasDefault = card.DefaultProfile.IsChecked == true;
        TranslationCards.Children.Remove(card);
        if (wasDefault)
            ((TranslationProfileCard)TranslationCards.Children[0]).DefaultProfile.IsChecked = true;
        RefreshTranslationCards();
    }

    private void RefreshTranslationCards()
    {
        foreach (TranslationProfileCard card in TranslationCards.Children)
            card.RemoveProfile.Visibility = TranslationCards.Children.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }
    private void OpenGroqKeys(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://console.groq.com/keys") { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception) { Error.Text = UiText.Get("GroqKeysOpenError"); }
    }

    private void RefreshLocalState()
    {
        var small = LocalModel.SelectedIndex == 1;
        var installed = LocalSpeechModels.IsInstalled(_draft.Providers["local"].Model);
        LocalState.Text = _modelDownload is not null ? UiText.Get("ModelsDownloading")
            : installed ? UiText.Get("ModelsReady")
            : UiText.Get("ModelsNeeded");
        LocalModel.IsEnabled = _modelDownload is null;
        DownloadLocalModels.IsEnabled = _modelDownload is null;
        DownloadLocalModels.Content = installed ? UiText.Get("RedownloadModels")
            : UiText.Get(small ? "DownloadSmall" : "DownloadTiny");
    }

    private void LocalModelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_profile != "local" || LocalModel.SelectedIndex < 0)
            return;
        _draft.Providers["local"].Model = LocalModel.SelectedIndex == 1 ? LocalSpeechModels.SmallModel : "Whisper Tiny Q5";
        RefreshLocalState();
    }

    private async void InstallLocalModels(object sender, RoutedEventArgs e)
    {
        using var download = new CancellationTokenSource();
        _modelDownload = download;
        Error.Text = "";
        RefreshLocalState();
        try { await LocalSpeechModels.InstallAsync(download.Token, _draft.Providers["local"].Model); }
        catch (OperationCanceledException) when (download.IsCancellationRequested) { }
        catch (Exception exception) when (exception is HttpRequestException or IOException or
            UnauthorizedAccessException or OperationCanceledException or OperationError)
        {
            Error.Text = exception is OperationError ? exception.Message : UiText.Get("ModelDownloadError");
        }
        finally
        {
            _modelDownload = null;
            if (IsLoaded)
                RefreshLocalState();
        }
    }
    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void SwitchSection(Section section)
    {
        if (section == _section)
            return;
        try { StageProfile(); }
        catch (CryptographicException)
        {
            Error.Text = UiText.Get("EncryptError");
            return;
        }
        _section = section;
        TranslationPanel.Visibility = section == Section.Translation ? Visibility.Visible : Visibility.Collapsed;
        ServicesPanel.Visibility = section == Section.Speech ? Visibility.Visible : Visibility.Collapsed;
        GeneralPanel.Visibility = section == Section.General ? Visibility.Visible : Visibility.Collapsed;
        SettingsScroll.ScrollToTop();
        TranslationTab.Tag = section == Section.Translation ? "Selected" : null;
        SpeechTab.Tag = section == Section.Speech ? "Selected" : null;
        GeneralTab.Tag = section == Section.General ? "Selected" : null;
        if (section != Section.Speech)
        {
            _profile = null;
            return;
        }

        _loadingProviders = true;
        try
        {
            Profile.ItemsSource = Providers;
            Profile.SelectedValue = _draft.SpeechProvider;
        }
        finally { _loadingProviders = false; }
        LoadProfile((Provider)Profile.SelectedItem);

    }

    private void Save(object sender, RoutedEventArgs e)
    {
        try
        {
            Error.Text = "";
            StageProfile();
            var cards = TranslationCards.Children.Cast<TranslationProfileCard>().ToArray();
            foreach (var card in cards)
            {
                try { card.Stage(); }
                catch (OperationError)
                {
                    SwitchSection(Section.Translation);
                    Dispatcher.BeginInvoke(() => card.BaseUrl.BringIntoView());
                    throw;
                }
            }
            _draft.TranslationProfiles = cards.Select(card => card.Profile).ToList();
            _draft.DefaultTranslationProfile = Math.Max(0, Array.FindIndex(cards, card => card.DefaultProfile.IsChecked == true));
            foreach (var provider in Providers)
            {
                if (provider.Id == "local")
                    continue;
                try { ProviderClient.Endpoint(_draft.Providers[provider.Id].BaseUrl); }
                catch (OperationError)
                {
                    SwitchSection(Section.Speech);
                    Profile.SelectedValue = provider.Id;
                    throw new OperationError(UiText.Get("InvalidProviderUrl"));
                }
            }
            _draft.ManualSource = (string)DefaultSource.SelectedValue;
            var source = AutoDetectSource.IsChecked == true ? Languages.Detect.Code : _draft.ManualSource;
            if (source != _draft.Source)
                _draft.LastSource = source;
            _draft.Source = source;
            _draft.Target = (string)DefaultTarget.SelectedValue;
            _draft.UiLanguage = InterfaceLanguage.SelectedValue as string == "en" ? "en" : "fa";
            _draft.Dark = DarkTheme.IsChecked == true;
            _draft.KeepTranslatorOnTop = TranslatorOnTop.IsChecked == true;
            _draft.StartWithWindows = AutoStart.IsChecked == true;
            _draft.SpeechSpeed = (PlaybackSpeed)SpeechSpeed.SelectedIndex;
            _draft.FontSize = TextSize.Value;
            _draft.Opacity = OverlayOpacity.Value / 100;
            _draft.OpenHotkey = OpenShortcut.Text.Trim();
            _draft.SelectionHotkey = SelectionShortcut.Text.Trim();
            _draft.ClipboardHotkey = ClipboardShortcut.Text.Trim();
            _draft.LiveHotkey = LiveShortcut.Text.Trim();
            _apply(_draft);
            DialogResult = true;
        }
        catch (OperationError exception) { Error.Text = exception.Message; }
        catch (CryptographicException) { Error.Text = UiText.Get("EncryptError"); }
    }
}
