using System.ComponentModel;
using System.Windows;
using FlowiseTrace.App.Infrastructure;
using FlowiseTrace.App.ViewModels;

namespace FlowiseTrace.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;
    private bool _syncing;

    public SettingsWindow(SettingsViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        ThemeManager.AttachWindow(this);

        _syncing = true;
        CredentialPasswordBox.Password = viewModel.CredentialText;
        _syncing = false;

        viewModel.CloseRequested += saved => DialogResult = saved;
        viewModel.FocusRequested += field => Dispatcher.BeginInvoke(() => FocusField(field));
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Loaded += (_, _) =>
        {
            if (string.IsNullOrEmpty(viewModel.BaseUrlText))
            {
                FocusField(SettingsField.BaseUrl);
            }
            else if (string.IsNullOrEmpty(viewModel.CredentialText) || !string.IsNullOrEmpty(viewModel.TestAgentflowText))
            {
                FocusField(SettingsField.Credential);
            }
            else
            {
                FocusField(SettingsField.TestAgentflow);
            }
        };
    }

    private void FocusField(SettingsField field)
    {
        UIElement target = field switch
        {
            SettingsField.BaseUrl => BaseUrlBox,
            SettingsField.Credential => _viewModel.IsCredentialVisible ? CredentialTextBox : CredentialPasswordBox,
            _ => TestAgentflowBox,
        };
        target.Focus();
        if (target is System.Windows.Controls.TextBox box)
        {
            box.CaretIndex = box.Text.Length;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _viewModel.CancelPendingCheck();
        base.OnClosing(e);
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (!_syncing)
        {
            _viewModel.CredentialText = CredentialPasswordBox.Password;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.CredentialText) && CredentialPasswordBox.Password != _viewModel.CredentialText)
        {
            _syncing = true;
            CredentialPasswordBox.Password = _viewModel.CredentialText;
            _syncing = false;
        }
    }

    private void OnRevealClick(object sender, RoutedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_viewModel.IsCredentialVisible)
            {
                CredentialTextBox.Focus();
                CredentialTextBox.CaretIndex = CredentialTextBox.Text.Length;
            }
            else
            {
                CredentialPasswordBox.Focus();
            }
        });
    }
}
