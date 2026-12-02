using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace FloatingTranslator.Views;

public partial class TranslationProgress : UserControl
{
    public TranslationProgress() => InitializeComponent();

    private void UpdateAnimation(object sender, DependencyPropertyChangedEventArgs e)
    {
        var animation = (Storyboard)Resources["PulseDots"];
        if (IsVisible && SystemParameters.ClientAreaAnimation)
            animation.Begin(this, isControllable: true);
        else
            animation.Remove(this);
    }
}
