using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Input;
using System.Windows.Threading;
using FlowiseTrace.App.Infrastructure;
using FlowiseTrace.Core;

namespace FlowiseTrace.App.ViewModels;

public enum StatusKind
{
    None,
    Success,
    Warning,
    Error,
    Info,
}

public sealed class MainViewModel : ObservableObject
{
    public const int LargeBatchThreshold = 100;

    private readonly AppServices _services;
    private readonly DispatcherTimer _copyFeedback;
    private CancellationTokenSource? _cts;

    private bool _isSingleMode = true;
    private string _executionIdText = string.Empty;
    private string _agentflowText = string.Empty;
    private string _countText;
    private bool _isBusy;
    private bool _isCancelling;
    private ConnectionState _connectionState;
    private string _connectionTooltip = string.Empty;

    private string? _messageText;
    private StatusKind _messageKind;

    private bool _showProgress;
    private string _progressTitle = string.Empty;
    private string _progressCounter = string.Empty;
    private string _progressDetail = string.Empty;
    private double _progressValue;
    private double _progressMaximum = 1;
    private bool _progressIndeterminate = true;

    private bool _showResult;
    private StatusKind _resultKind;
    private string _resultTitle = string.Empty;
    private string? _resultDetail;
    private string? _resultWarning;
    private string? _resultPath;
    private string? _resultFilePath;
    private string? _resultFolderPath;
    private string? _failureDetails;
    private bool _showFailureDetails;
    private string _copyLabel = "Copy path";

    public MainViewModel(AppServices services)
    {
        _services = services;
        _countText = services.Settings.BatchCount.ToString(CultureInfo.InvariantCulture);
        _copyFeedback = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _copyFeedback.Tick += (_, _) =>
        {
            _copyFeedback.Stop();
            CopyLabel = ResultFilePath is not null ? "Copy path" : "Copy folder path";
        };

        PrimaryCommand = new RelayCommand(() => _ = RunPrimaryAsync(), () => !IsBusy);
        CancelCommand = new RelayCommand(Cancel, () => IsBusy && !_isCancelling);
        OpenLogCommand = new RelayCommand(() => ReportShellError(ShellActions.OpenFile(ResultFilePath!)), () => ResultFilePath is not null);
        OpenFolderCommand = new RelayCommand(() => ReportShellError(ShellActions.ShowInExplorer((ResultFilePath ?? ResultFolderPath)!)),
            () => ResultFilePath is not null || ResultFolderPath is not null);
        CopyPathCommand = new RelayCommand(CopyPath, () => ResultFilePath is not null || ResultFolderPath is not null);
        OpenExecutionsCommand = new RelayCommand(OpenExecutions);
        ToggleDetailsCommand = new RelayCommand(() => ShowFailureDetails = !ShowFailureDetails);
        PasteExecutionCommand = new RelayCommand(() => PasteInto(text => ExecutionIdText = text), () => !IsBusy);
        PasteAgentflowCommand = new RelayCommand(() => PasteInto(text => AgentflowText = text), () => !IsBusy);
        RefreshConnectionState();
    }

    /// <summary>Asks the user to confirm a large batch (set by the view).</summary>
    public Func<int, bool> ConfirmLargeBatch { get; set; } = _ => true;

    public ICommand PrimaryCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand OpenLogCommand { get; }

    public ICommand OpenFolderCommand { get; }

    public ICommand CopyPathCommand { get; }

    public ICommand OpenExecutionsCommand { get; }

    public ICommand ToggleDetailsCommand { get; }

    public ICommand PasteExecutionCommand { get; }

    public ICommand PasteAgentflowCommand { get; }

    public AppServices Services => _services;

    public string VersionText { get; } = "v" + AppInfo.Version;

    public bool IsSingleMode
    {
        get => _isSingleMode;
        set
        {
            if (Set(ref _isSingleMode, value))
            {
                OnPropertyChanged(nameof(IsBatchMode));
                OnPropertyChanged(nameof(PrimaryButtonText));
                ClearStatus();
            }
        }
    }

    public bool IsBatchMode
    {
        get => !_isSingleMode;
        set => IsSingleMode = !value;
    }

    public string ExecutionIdText
    {
        get => _executionIdText;
        set
        {
            if (Set(ref _executionIdText, value) && _messageKind == StatusKind.Error)
            {
                MessageText = null;
            }
        }
    }

    public string AgentflowText
    {
        get => _agentflowText;
        set
        {
            if (Set(ref _agentflowText, value) && _messageKind == StatusKind.Error)
            {
                MessageText = null;
            }
        }
    }

    public string CountText
    {
        get => _countText;
        set
        {
            if (Set(ref _countText, value))
            {
                OnPropertyChanged(nameof(PrimaryButtonText));
                if (TryParseCount(value, out var count))
                {
                    _services.SaveBatchCount(count);
                }
            }
        }
    }

    public string PrimaryButtonText
    {
        get
        {
            if (IsSingleMode)
            {
                return "Get execution log";
            }

            return TryParseCount(CountText, out var count)
                ? count == 1 ? "Download 1 execution" : $"Download {count.ToString(CultureInfo.InvariantCulture)} executions"
                : "Download executions";
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanEdit));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool CanEdit => !IsBusy;

    public ConnectionState ConnectionState
    {
        get => _connectionState;
        private set => Set(ref _connectionState, value);
    }

    public string ConnectionTooltip
    {
        get => _connectionTooltip;
        private set => Set(ref _connectionTooltip, value);
    }

    public string? MessageText
    {
        get => _messageText;
        private set
        {
            if (Set(ref _messageText, value))
            {
                OnPropertyChanged(nameof(ShowMessage));
            }
        }
    }

    public StatusKind MessageKind
    {
        get => _messageKind;
        private set => Set(ref _messageKind, value);
    }

    public bool ShowMessage => !string.IsNullOrEmpty(MessageText);

    public bool ShowProgress
    {
        get => _showProgress;
        private set => Set(ref _showProgress, value);
    }

    public string ProgressTitle
    {
        get => _progressTitle;
        private set => Set(ref _progressTitle, value);
    }

    public string ProgressCounter
    {
        get => _progressCounter;
        private set => Set(ref _progressCounter, value);
    }

    public string ProgressDetail
    {
        get => _progressDetail;
        private set => Set(ref _progressDetail, value);
    }

    public double ProgressValue
    {
        get => _progressValue;
        private set => Set(ref _progressValue, value);
    }

    public double ProgressMaximum
    {
        get => _progressMaximum;
        private set => Set(ref _progressMaximum, value);
    }

    public bool ProgressIndeterminate
    {
        get => _progressIndeterminate;
        private set => Set(ref _progressIndeterminate, value);
    }

    public bool ShowResult
    {
        get => _showResult;
        private set => Set(ref _showResult, value);
    }

    public StatusKind ResultKind
    {
        get => _resultKind;
        private set => Set(ref _resultKind, value);
    }

    public string ResultTitle
    {
        get => _resultTitle;
        private set => Set(ref _resultTitle, value);
    }

    public string? ResultDetail
    {
        get => _resultDetail;
        private set => Set(ref _resultDetail, value);
    }

    public string? ResultWarning
    {
        get => _resultWarning;
        private set => Set(ref _resultWarning, value);
    }

    /// <summary>Path shown in the result, relative to the application folder; the full path is the tooltip.</summary>
    public string? ResultPath
    {
        get => _resultPath;
        private set => Set(ref _resultPath, value);
    }

    public string? ResultFullPath => ResultFilePath ?? ResultFolderPath;

    public string? ResultFilePath
    {
        get => _resultFilePath;
        private set
        {
            if (Set(ref _resultFilePath, value))
            {
                OnPropertyChanged(nameof(CanOpenLog));
                OnPropertyChanged(nameof(HasResultPath));
                OnPropertyChanged(nameof(ResultFullPath));
            }
        }
    }

    public string? ResultFolderPath
    {
        get => _resultFolderPath;
        private set
        {
            if (Set(ref _resultFolderPath, value))
            {
                OnPropertyChanged(nameof(HasResultPath));
                OnPropertyChanged(nameof(ResultFullPath));
            }
        }
    }

    public bool CanOpenLog => ResultFilePath is not null;

    public bool HasResultPath => ResultFilePath is not null || ResultFolderPath is not null;

    public string? FailureDetails
    {
        get => _failureDetails;
        private set
        {
            if (Set(ref _failureDetails, value))
            {
                OnPropertyChanged(nameof(HasFailureDetails));
            }
        }
    }

    public bool HasFailureDetails => !string.IsNullOrEmpty(FailureDetails);

    public bool ShowFailureDetails
    {
        get => _showFailureDetails;
        private set
        {
            if (Set(ref _showFailureDetails, value))
            {
                OnPropertyChanged(nameof(DetailsToggleText));
            }
        }
    }

    public string DetailsToggleText => ShowFailureDetails ? "Hide details" : "Show details";

    public string CopyLabel
    {
        get => _copyLabel;
        private set => Set(ref _copyLabel, value);
    }

    public static bool TryParseCount(string? text, out int count) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out count)
        && count is >= 1 and <= AppSettings.MaxBatchCount;

    public void RefreshConnectionState()
    {
        ConnectionState = _services.GetConnectionState();
        ConnectionTooltip = ConnectionState switch
        {
            ConnectionState.NotConfigured => "Not configured — open Settings",
            ConnectionState.Unverified => "Configured · connection not verified yet",
            ConnectionState.Verified => "Connected",
            _ => "Connection problem: " + (_services.ProblemMessage ?? "check Settings"),
        };
    }

    public void OnClosing() => _cts?.Cancel();

    private async Task RunPrimaryAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (IsSingleMode)
        {
            await RunSingleAsync();
        }
        else
        {
            await RunBatchAsync();
        }
    }

    private async Task RunSingleAsync()
    {
        ClearStatus();
        if (!FlowiseIds.TryParseUuid(ExecutionIdText, out var executionId))
        {
            ShowMessageText(string.IsNullOrWhiteSpace(ExecutionIdText) ? "Enter an Execution ID." : "Enter a valid Execution ID (UUID).", StatusKind.Error);
            return;
        }

        var connection = _services.TryCreateConnection(out var error);
        if (connection is null)
        {
            ShowMessageText(error!, StatusKind.Error);
            return;
        }

        BeginBusy("Downloading execution…");
        using var cts = _cts = new CancellationTokenSource();
        try
        {
            using var client = new FlowiseClient(_services.Http, connection);
            var exporter = new SingleExecutionExporter(client, _services.CreateFileStore());
            var result = await Task.Run(() => exporter.ExportAsync(executionId, cts.Token), cts.Token);
            _services.MarkVerified(connection.BaseUri, connection.Credential);
            ShowSingleResult(result);
        }
        catch (OperationCanceledException)
        {
            ShowMessageText("Cancelled. Nothing was saved.", StatusKind.Info);
        }
        catch (FlowiseApiException ex)
        {
            TrackConnection(connection, ex);
            ShowMessageText(ex.Message, StatusKind.Error);
        }
        catch (Exception ex) when (ex is ExecutionValidationException or ExportFileException)
        {
            ShowMessageText(ex.Message, StatusKind.Error);
        }
        catch (Exception ex)
        {
            ShowMessageText(UnexpectedError(ex), StatusKind.Error);
        }
        finally
        {
            EndBusy();
        }
    }

    private async Task RunBatchAsync()
    {
        ClearStatus();
        if (!TryParseCount(CountText, out var count))
        {
            ShowMessageText($"Enter a whole number of executions from 1 to {AppSettings.MaxBatchCount}.", StatusKind.Error);
            return;
        }

        var connection = _services.TryCreateConnection(out var error);
        if (connection is null)
        {
            ShowMessageText(error!, StatusKind.Error);
            return;
        }

        var input = FlowiseIds.ParseAgentflow(AgentflowText, connection.BaseUri);
        if (!input.IsValid)
        {
            ShowMessageText(input.Message!, StatusKind.Error);
            return;
        }

        if (count > LargeBatchThreshold && !ConfirmLargeBatch(count))
        {
            return;
        }

        _services.SaveBatchCount(count);
        BeginBusy("Collecting executions…");
        using var cts = _cts = new CancellationTokenSource();
        var progress = new Progress<BatchProgress>(OnBatchProgress);
        try
        {
            using var client = new FlowiseClient(_services.Http, connection);
            var exporter = new BatchExecutionExporter(client, _services.CreateFileStore());
            var result = await Task.Run(() => exporter.ExportAsync(input.Id, count, progress, cts.Token), CancellationToken.None);
            if (result.SystemErrorKind is { } kind)
            {
                TrackConnection(connection, new FlowiseApiException(kind, result.SystemError!));
            }
            else if (!result.Cancelled)
            {
                _services.MarkVerified(connection.BaseUri, connection.Credential);
            }

            ShowBatchResult(result);
        }
        catch (ExportFileException ex)
        {
            ShowMessageText(ex.Message, StatusKind.Error);
        }
        catch (Exception ex)
        {
            ShowMessageText(UnexpectedError(ex), StatusKind.Error);
        }
        finally
        {
            EndBusy();
        }
    }

    private void OnBatchProgress(BatchProgress p)
    {
        if (!IsBusy || _isCancelling)
        {
            return;
        }

        if (p.Phase == BatchPhase.Listing)
        {
            ProgressTitle = "Collecting executions…";
            ProgressIndeterminate = true;
            ProgressCounter = string.Empty;
            ProgressDetail = string.Empty;
            return;
        }

        ProgressTitle = "Downloading executions";
        ProgressIndeterminate = false;
        ProgressMaximum = Math.Max(1, p.Total);
        ProgressValue = p.Completed;
        ProgressCounter = $"{p.Completed} / {p.Total}";
        ProgressDetail = $"{p.Saved} saved · {p.Failed} failed";
    }

    private void ShowSingleResult(SingleExportResult result)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(result.State))
        {
            parts.Add("State: " + result.State);
        }

        if (result.EntryCount is int entries)
        {
            parts.Add(entries == 1 ? "1 entry" : $"{entries} entries");
        }

        ShowResultPanel(
            result.Warning is null ? StatusKind.Success : StatusKind.Warning,
            result.Reused ? "Execution exported · same file reused" : "Execution exported",
            parts.Count > 0 ? string.Join(" · ", parts) : null,
            result.Warning,
            filePath: result.FilePath,
            folderPath: null,
            failures: null);
    }

    private void ShowBatchResult(BatchExportResult r)
    {
        string title;
        StatusKind kind;
        var details = new List<string>();

        if (r.SystemError is not null)
        {
            kind = StatusKind.Error;
            title = r.SystemError;
            if (r.Saved > 0)
            {
                details.Add($"{Executions(r.Saved)} exported before the error.");
            }
        }
        else if (r.Cancelled)
        {
            kind = StatusKind.Info;
            title = r.Saved == 0 ? "Cancelled · nothing was saved" : $"Cancelled · {Executions(r.Saved)} exported";
        }
        else if (r.Selected == 0)
        {
            kind = StatusKind.Info;
            title = "No executions found for this Agentflow";
        }
        else if (r.Failed == 0)
        {
            kind = StatusKind.Success;
            title = r.Saved >= r.Requested
                ? $"{Executions(r.Saved)} exported"
                : $"{Executions(r.Saved)} exported — {r.Requested} requested";
        }
        else
        {
            kind = StatusKind.Warning;
            title = $"{r.Saved} exported · {r.Failed} failed";
            if (r.Selected < r.Requested)
            {
                title += $" — {r.Requested} requested";
            }
        }

        if (r.ListingIncomplete && r.SystemError is null && !r.Cancelled)
        {
            details.Add(r.AvailableTotal is int total
                ? $"Incomplete pagination: only {r.Selected} of {total} available executions could be listed."
                : "Incomplete pagination: the executions list could not be read completely.");
        }

        var warning = r.WarningCount switch
        {
            0 => null,
            1 => "1 file keeps executionData as received (it could not be expanded).",
            _ => $"{r.WarningCount} files keep executionData as received (it could not be expanded).",
        };

        string? failures = null;
        if (r.Failures.Count > 0)
        {
            var width = BatchFolder.IndexWidth(r.Requested);
            var builder = new StringBuilder();
            foreach (var failure in r.Failures)
            {
                builder.Append(failure.Index.ToString(CultureInfo.InvariantCulture).PadLeft(width, '0'))
                    .Append("  ").Append(failure.ExecutionId.ToString("D")).Append(" — ").AppendLine(failure.Message);
            }

            failures = builder.ToString().TrimEnd();
        }

        ShowResultPanel(kind, title, details.Count > 0 ? string.Join(Environment.NewLine, details) : null, warning,
            filePath: null, folderPath: r.FolderPath, failures);
    }

    /// <summary>No stack trace and no exception text in the UI: only the type name for troubleshooting.</summary>
    private static string UnexpectedError(Exception ex) => $"Unexpected error ({ex.GetType().Name}). The operation was stopped.";

    private static string Executions(int count) => count == 1 ? "1 execution" : $"{count} executions";

    private void ShowResultPanel(StatusKind kind, string title, string? detail, string? warning, string? filePath, string? folderPath, string? failures)
    {
        ResultKind = kind;
        ResultTitle = title;
        ResultDetail = detail;
        ResultWarning = warning;
        ResultFilePath = filePath;
        ResultFolderPath = folderPath;
        var full = filePath ?? folderPath;
        ResultPath = full is null ? null : Path.GetRelativePath(_services.ApplicationDirectory, full);
        CopyLabel = filePath is not null ? "Copy path" : "Copy folder path";
        FailureDetails = failures;
        ShowFailureDetails = false;
        ShowResult = true;
        CommandManager.InvalidateRequerySuggested();
    }

    private void TrackConnection(FlowiseConnection connection, FlowiseApiException ex)
    {
        if (ex.IsConnectionProblem)
        {
            _services.MarkProblem(connection.BaseUri, connection.Credential, ex.Message);
        }
        else if (ex.Kind is FlowiseErrorKind.NotFound)
        {
            // Authentication and permission checks passed before the lookup.
            _services.MarkVerified(connection.BaseUri, connection.Credential);
        }

        RefreshConnectionState();
    }

    private void BeginBusy(string title)
    {
        _isCancelling = false;
        ProgressTitle = title;
        ProgressCounter = string.Empty;
        ProgressDetail = string.Empty;
        ProgressIndeterminate = true;
        ProgressValue = 0;
        ShowProgress = true;
        IsBusy = true;
    }

    private void EndBusy()
    {
        _cts = null;
        _isCancelling = false;
        ShowProgress = false;
        IsBusy = false;
        RefreshConnectionState();
    }

    private void Cancel()
    {
        if (_cts is null || _isCancelling)
        {
            return;
        }

        _isCancelling = true;
        ProgressTitle = "Cancelling…";
        CommandManager.InvalidateRequerySuggested();
        _cts.Cancel();
    }

    private void ClearStatus()
    {
        MessageText = null;
        MessageKind = StatusKind.None;
        ShowResult = false;
        ResultFilePath = null;
        ResultFolderPath = null;
        FailureDetails = null;
        ShowFailureDetails = false;
    }

    private void ShowMessageText(string text, StatusKind kind)
    {
        MessageKind = kind;
        MessageText = text;
    }

    private void CopyPath()
    {
        var path = ResultFullPath;
        if (path is null)
        {
            return;
        }

        if (ShellActions.CopyText(path))
        {
            CopyLabel = "Copied";
            _copyFeedback.Stop();
            _copyFeedback.Start();
        }
        else
        {
            CopyLabel = "Clipboard busy — try again";
        }
    }

    private void OpenExecutions()
    {
        try
        {
            Directory.CreateDirectory(_services.ExecutionsRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowMessageText($"Cannot create {_services.ExecutionsRoot}. Move FlowiseTrace to a folder you can write to.", StatusKind.Error);
            return;
        }

        ReportShellError(ShellActions.ShowInExplorer(_services.ExecutionsRoot));
    }

    private void ReportShellError(string? error)
    {
        if (error is not null)
        {
            ShowMessageText(error, StatusKind.Error);
        }
    }

    private static void PasteInto(Action<string> setter)
    {
        var text = ShellActions.ReadClipboardText();
        if (!string.IsNullOrWhiteSpace(text))
        {
            setter(text.Trim());
        }
    }
}
