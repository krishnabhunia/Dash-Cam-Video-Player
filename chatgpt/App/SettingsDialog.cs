using System.Windows;
using System.Windows.Controls;

namespace Qubo;

internal sealed class SettingsDialog : Window
{
    private readonly CheckBox beta;
    internal bool IncludeBeta => beta.IsChecked == true;
    internal SettingsDialog(Window owner, bool includeBeta)
    {
        Owner = owner; Title = "Qubo Player settings"; SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var stack = new StackPanel { Margin = new Thickness(22), MinWidth = 290 };
        stack.Children.Add(new TextBlock {Text = "Software updates", FontSize = 20, FontWeight = FontWeights.SemiBold});
        beta = new CheckBox {Content = "Include beta versions", IsChecked = includeBeta, Margin = new Thickness(0,16,0,18)};
        stack.Children.Add(beta);
        var button = new Button {Content = "Save and check for updates", Padding = new Thickness(12,6,12,6), IsDefault = true};
        button.Click += (_, _) => DialogResult = true;
        stack.Children.Add(button); Content = stack;
    }
}
