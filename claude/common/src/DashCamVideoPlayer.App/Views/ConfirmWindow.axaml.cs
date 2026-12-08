using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace DashCamVideoPlayer.App.Views;

/// <summary>A question with Cancel and one action button. ShowDialog returns true only for the action.</summary>
public partial class ConfirmWindow : Window
{
    public ConfirmWindow() : this("", "", Array.Empty<string>(), "OK", false) { }

    public ConfirmWindow(string title, string heading, IReadOnlyList<string> lines, string actionText, bool isDowngrade, string cancelText = "Cancel")
    {
        InitializeComponent();
        Title = title;
        HeadingText.Text = heading;
        foreach (var line in lines) LineList.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap });
        ActionLabel.Text = actionText;
        CancelLabel.Text = cancelText;
        if (isDowngrade) ActionButton.Classes.Add("down");
    }

    private void OnAction(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
