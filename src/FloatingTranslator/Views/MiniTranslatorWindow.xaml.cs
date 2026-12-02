using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTranslator.ViewModels;

namespace FloatingTranslator.Views;

public partial class MiniTranslatorWindow : Window
{
    private bool _windowLostFocus;
    private double _resizeStartX;
    private double _resizeStartLeft;
    private double _resizeStartWidth;
    public event Action? CollapseRequested;
    public event Action? ExpandRequested;

    public MiniTranslatorWindow(TranslatorViewModel model)
    {
        InitializeComponent();
        DataContext = model;
    }

    public void FocusInput()
    {
        MiniInput.Focus();
        MiniInput.SelectAll();
        _windowLostFocus = false;
    }

    private void RememberFocusLoss(object? sender, EventArgs e) => _windowLostFocus = true;

    private void SelectOnKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus == MiniInput)
            MiniInput.SelectAll();
    }

    private void SelectOnRefocus(object sender, MouseButtonEventArgs e)
    {
        if (MiniInput.IsKeyboardFocused && !_windowLostFocus)
            return;
        FocusInput();
        e.Handled = true;
    }

    private void ClearInput(object sender, RoutedEventArgs e)
    {
        ((TranslatorViewModel)DataContext).Input = "";
        FocusInput();
    }

    private void DragSurface(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource != sender || e.LeftButton != MouseButtonState.Pressed)
            return;
        e.Handled = true;
        DragMove();
    }

    private void ExitMini(object sender, RoutedEventArgs e) => CollapseRequested?.Invoke();
    private void OpenFull(object sender, RoutedEventArgs e) => ExpandRequested?.Invoke();

    private void BeginResize(object sender, DragStartedEventArgs e)
    {
        _resizeStartX = PointToScreen(Mouse.GetPosition(this)).X;
        _resizeStartLeft = Left;
        _resizeStartWidth = ActualWidth;
    }

    private void ResizeWidth(object sender, DragDeltaEventArgs e)
    {
        double delta = (PointToScreen(Mouse.GetPosition(this)).X - _resizeStartX) / VisualTreeHelper.GetDpi(this).DpiScaleX;
        bool fromLeft = sender == ResizeLeft;
        Width = Math.Clamp(_resizeStartWidth + (fromLeft ? -delta : delta), MinWidth, MaxWidth);
        if (fromLeft)
            Left = _resizeStartLeft + _resizeStartWidth - Width;
    }

    private void HandleKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;
        e.Handled = true;
        CollapseRequested?.Invoke();
    }
}
