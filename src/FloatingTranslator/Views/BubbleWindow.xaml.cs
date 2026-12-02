using System.Windows;
using System.Windows.Input;

namespace FloatingTranslator.Views;

public partial class BubbleWindow : Window
{
    private Point? _press;
    private bool _dragged;
    public event Action? OpenRequested;
    public event Action? MiniRequested;
    public event Action? ExitRequested;

    public BubbleWindow() => InitializeComponent();

    private void TrackPress(object sender, MouseButtonEventArgs e)
    {
        _press = e.GetPosition(this);
        _dragged = false;
    }

    private void TrackDrag(object sender, MouseEventArgs e)
    {
        if (_press is not { } press || e.LeftButton != MouseButtonState.Pressed)
            return;
        var current = e.GetPosition(this);
        if (Math.Abs(current.X - press.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - press.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        _press = null;
        _dragged = true;
        Bubble.ReleaseMouseCapture();
        DragMove();
        e.Handled = true;
    }

    private void EndPress(object sender, MouseButtonEventArgs e) => _press = null;
    private void Exit(object sender, RoutedEventArgs e) => ExitRequested?.Invoke();
    private void OpenMini(object sender, RoutedEventArgs e) => MiniRequested?.Invoke();

    private void Clicked(object sender, RoutedEventArgs e)
    {
        if (!_dragged)
            OpenRequested?.Invoke();
        _dragged = false;
    }
}
