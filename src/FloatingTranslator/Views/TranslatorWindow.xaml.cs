using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using FloatingTranslator.ViewModels;

namespace FloatingTranslator.Views;

public partial class TranslatorWindow : Window
{
    public event Action? SettingsRequested;
    public event Action? CollapseRequested;
    public event Action? ClipboardRequested;
    public event Action? HideRequested;
    public event Action? MiniRequested;
    public bool AllowClose { get; set; }

    public TranslatorWindow(TranslatorViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                CollapseRequested?.Invoke();
            }
        };
        Closing += (_, args) =>
        {
            if (AllowClose)
                return;
            args.Cancel = true;
            Dispatcher.BeginInvoke(() => HideRequested?.Invoke());
        };
    }

    public void FocusInput() => InputBox.Focus();
    private void OpenSettings(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();
    private void OpenMini(object sender, RoutedEventArgs e) => MiniRequested?.Invoke();
    private void ClearInput(object sender, RoutedEventArgs e)
    {
        ((TranslatorViewModel)DataContext).Input = "";
        FocusInput();
    }

    private void Collapse(object sender, RoutedEventArgs e) => CollapseRequested?.Invoke();
    private void HideToTray(object sender, RoutedEventArgs e) => HideRequested?.Invoke();
    private void TranslateClipboard(object sender, RoutedEventArgs e) => ClipboardRequested?.Invoke();
}

public sealed class TextDirection : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length > 1 && values[1] is Language language && language != Languages.Detect)
            return language.Rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        if (values[0] is string text)
        {
            foreach (var rune in text.EnumerateRunes())
            {
                if (!Rune.IsLetter(rune))
                    continue;
                return rune.Value is >= 0x0590 and <= 0x08FF or >= 0xFB1D and <= 0xFEFF
                    ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            }
        }
        return FlowDirection.RightToLeft;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
