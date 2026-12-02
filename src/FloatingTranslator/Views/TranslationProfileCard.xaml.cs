using System.Windows;
using System.Windows.Controls;
using FloatingTranslator.Services;

namespace FloatingTranslator.Views;

public partial class TranslationProfileCard : UserControl
{
    private readonly SecretEntry _key;
    internal TranslationProfile Profile { get; }
    internal event Action<TranslationProfileCard>? RemoveRequested;

    internal TranslationProfileCard(TranslationProfile profile)
    {
        Profile = profile;
        InitializeComponent();
        _key = new(ApiKey);
        Kind.SelectedValue = Profile.Kind;
        LoadOptions();
    }

    private void ChangeKind(object sender, SelectionChangedEventArgs e)
    {
        if (Kind.SelectedValue is not string kind || kind == Profile.Kind)
            return;
        Profile.Kind = kind;
        Profile.Options = AppSettings.DefaultProviders()[kind];
        LoadOptions();
    }

    private void LoadOptions()
    {
        BaseUrl.Text = Profile.Options.BaseUrl;
        Model.Text = Profile.Options.Model;
        Region.Text = Profile.Options.Region;
        _key.Load(Profile.Options);
        RegionField.Visibility = Profile.Kind == "azure" ? Visibility.Visible : Visibility.Collapsed;
        ModelLabel.Text = Profile.Kind switch
        {
            "azure" => UiText.Get("CategoryOptional"), "google" => UiText.Get("ModelOptional"), _ => UiText.Get("ModelName")
        };
    }

    internal void Stage()
    {
        Profile.Options.BaseUrl = BaseUrl.Text.Trim();
        Profile.Options.Model = Model.Text.Trim();
        Profile.Options.Region = Region.Text.Trim();
        ProviderClient.Endpoint(Profile.Options.BaseUrl);
        _key.Save(Profile.Options);
    }

    private void Remove(object sender, RoutedEventArgs e) => RemoveRequested?.Invoke(this);
}
