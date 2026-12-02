using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using FloatingTranslator.Platform;
using FloatingTranslator.ViewModels;

namespace FloatingTranslator.Views;

public partial class CaptionWindow : Window
{
    private readonly TranslatorViewModel _model;
    private readonly DispatcherTimer _expiry = new() { Interval = TimeSpan.FromSeconds(7) };

    public CaptionWindow(TranslatorViewModel model)
    {
        _model = model;
        InitializeComponent();
        DataContext = model;
        _expiry.Tick += (_, _) => ShowWaiting();
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(() => WindowPlacement.FitCaption(this));
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
                _expiry.Stop();
            else
                ShowWaiting();
        };
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(model.Caption) || !IsVisible || model.Caption.Length == 0)
                return;
            Caption.Text = model.Caption;
            _expiry.Stop();
            _expiry.Start();
        };
    }

    private void ShowWaiting()
    {
        _expiry.Stop();
        Caption.Text = _model.LiveStatus;
    }

    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }
}
