using System.Windows;
using FlowiseTrace.App.Infrastructure;
using FlowiseTrace.Core;

namespace FlowiseTrace.App.Views;

/// <summary>Product information. Shows only local, static data; makes no network requests.</summary>
public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        ThemeManager.AttachWindow(this);
        ProductText.Text = AppInfo.ProductName;
        VersionText.Text = $"Version {AppInfo.Version}";
        TaglineText.Text = AppInfo.Tagline;
        AuthorText.Text = AppInfo.Author;
        CopyrightText.Text = AppInfo.Copyright;
        RepositoryLink.ToolTip = AppInfo.RepositoryUrl;
        ProfileLink.ToolTip = AppInfo.AuthorProfileUrl;
    }

    private void OnRepositoryClick(object sender, RoutedEventArgs e) => Open(AppInfo.RepositoryUrl);

    private void OnProfileClick(object sender, RoutedEventArgs e) => Open(AppInfo.AuthorProfileUrl);

    private void Open(string url)
    {
        var error = ShellActions.OpenLink(url);
        if (error is not null)
        {
            PromptWindow.Inform(this, "Link could not be opened", error);
        }
    }
}
