using System.Windows;
using System.Windows.Automation;
using FlowiseTrace.App.Infrastructure;

namespace FlowiseTrace.App.Views;

/// <summary>Compact confirmation / information dialog in the application style.</summary>
public partial class PromptWindow : Window
{
    private PromptWindow()
    {
        InitializeComponent();
        ThemeManager.AttachWindow(this);
    }

    public static bool Confirm(Window owner, string heading, string message, string primaryText)
    {
        var dialog = Create(owner, heading, message, primaryText);
        return dialog.ShowDialog() == true;
    }

    public static void Inform(Window? owner, string heading, string message)
    {
        var dialog = Create(owner, heading, message, "OK");
        dialog.CancelButton.Visibility = Visibility.Collapsed;
        dialog.PrimaryButton.Margin = new Thickness(0);
        dialog.PrimaryButton.IsCancel = true;
        dialog.ShowDialog();
    }

    private static PromptWindow Create(Window? owner, string heading, string message, string primaryText)
    {
        var dialog = new PromptWindow();
        if (owner is not null && owner.IsVisible)
        {
            dialog.Owner = owner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        dialog.HeadingText.Text = heading;
        dialog.MessageText.Text = message;
        dialog.MessageText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        dialog.PrimaryButton.Content = primaryText;
        AutomationProperties.SetName(dialog.PrimaryButton, primaryText);
        return dialog;
    }

    private void OnPrimaryClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
