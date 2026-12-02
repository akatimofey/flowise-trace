using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using FlowiseTrace.App.Infrastructure;
using FlowiseTrace.App.ViewModels;

namespace FlowiseTrace.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        ThemeManager.AttachWindow(this);
        viewModel.ConfirmLargeBatch = count => PromptWindow.Confirm(
            this,
            $"Download {count} executions?",
            "Large exports take longer and send more requests to Flowise.",
            "Download");
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Loaded += (_, _) => FocusInput();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _viewModel.OnClosing();
        base.OnClosing(e);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsSingleMode))
        {
            Dispatcher.BeginInvoke(FocusInput);
        }
    }

    private void FocusInput()
    {
        var box = _viewModel.IsSingleMode ? ExecutionIdBox : AgentflowBox;
        box.Focus();
        Keyboard.Focus(box);
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        var settings = new SettingsViewModel(_viewModel.Services, _viewModel.AgentflowText);
        var dialog = new SettingsWindow(settings) { Owner = this };
        dialog.ShowDialog();
        _viewModel.RefreshConnectionState();
    }

    private void OnAboutClick(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnCloseClick(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void OnCountPreviewTextInput(object sender, TextCompositionEventArgs e) => e.Handled = !e.Text.All(char.IsAsciiDigit);

    private void OnCountPasting(object sender, DataObjectPastingEventArgs e)
    {
        var text = e.DataObject.GetData(DataFormats.UnicodeText) as string;
        if (string.IsNullOrEmpty(text) || !text.Trim().All(char.IsAsciiDigit))
        {
            e.CancelCommand();
        }
    }
}
