using System.IO;
using System.Windows.Input;
using FlowiseTrace.App.Infrastructure;
using FlowiseTrace.Core;

namespace FlowiseTrace.App.ViewModels;

public enum SettingsField
{
    BaseUrl,
    Credential,
    TestAgentflow,
}

/// <summary>
/// Settings dialog: Base URL, one credential and the Test Agentflow used by Connect. Nothing is persisted until Save;
/// Cancel discards every change. Editing any field clears the previous Connect result.
/// </summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private CancellationTokenSource? _checkCts;
    private string _baseUrlText;
    private string _credentialText;
    private string _testAgentflowText;
    private string? _testBoundBaseUrl;
    private (string Text, string BaseUrl)? _parkedTestAgentflow;
    private Guid? _verifiedTestAgentflow;
    private bool _isCredentialVisible;
    private bool _isChecking;
    private string? _resultText;
    private StatusKind _resultKind;

    /// <param name="services">Application services.</param>
    /// <param name="batchAgentflowText">Current text of the main window's batch field, used to pre-fill the test field.</param>
    public SettingsViewModel(AppServices services, string? batchAgentflowText)
    {
        _services = services;
        _baseUrlText = services.Settings.BaseUrl ?? string.Empty;
        _credentialText = services.TryReadSavedCredential(out var error) ?? string.Empty;
        _testAgentflowText = TestAgentflow.InitialText(services.Settings, services.BaseUri, batchAgentflowText);
        _testBoundBaseUrl = _testAgentflowText.Length > 0 ? services.BaseUri?.ToString() : null;
        if (error is not null)
        {
            SetResult(error, StatusKind.Error);
        }

        ConnectCommand = new RelayCommand(() => _ = ConnectAsync(), () => !IsChecking);
        SaveCommand = new RelayCommand(Save, () => !IsChecking);
        ToggleCredentialCommand = new RelayCommand(() => IsCredentialVisible = !IsCredentialVisible);
        PasteTestAgentflowCommand = new RelayCommand(PasteTestAgentflow, () => !IsChecking);
    }

    /// <summary>Raised with true after a successful Save.</summary>
    public event Action<bool>? CloseRequested;

    /// <summary>Asks the view to focus the field that needs attention.</summary>
    public event Action<SettingsField>? FocusRequested;

    public ICommand ConnectCommand { get; }

    public ICommand SaveCommand { get; }

    public ICommand ToggleCredentialCommand { get; }

    public ICommand PasteTestAgentflowCommand { get; }

    public string BaseUrlText
    {
        get => _baseUrlText;
        set
        {
            if (Set(ref _baseUrlText, value))
            {
                InvalidateCheck();
                ReconcileTestAgentflow();
            }
        }
    }

    public string CredentialText
    {
        get => _credentialText;
        set
        {
            if (Set(ref _credentialText, value))
            {
                InvalidateCheck();
            }
        }
    }

    /// <summary>Agentflow ID or canvas URL for Connect only; it never limits Single or Batch exports.</summary>
    public string TestAgentflowText
    {
        get => _testAgentflowText;
        set
        {
            if (Set(ref _testAgentflowText, value ?? string.Empty))
            {
                // Typed or pasted by the user: no longer the remembered value of a particular Base URL.
                _testBoundBaseUrl = null;
                _parkedTestAgentflow = null;
                InvalidateCheck();
            }
        }
    }

    public bool IsCredentialVisible
    {
        get => _isCredentialVisible;
        set
        {
            if (Set(ref _isCredentialVisible, value))
            {
                OnPropertyChanged(nameof(IsCredentialHidden));
                OnPropertyChanged(nameof(RevealGlyph));
                OnPropertyChanged(nameof(RevealTooltip));
            }
        }
    }

    public bool IsCredentialHidden => !IsCredentialVisible;

    public string RevealGlyph => IsCredentialVisible ? "" : "";

    public string RevealTooltip => IsCredentialVisible ? "Hide credential" : "Show credential";

    public bool IsChecking
    {
        get => _isChecking;
        private set
        {
            if (Set(ref _isChecking, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string? ResultText
    {
        get => _resultText;
        private set => Set(ref _resultText, value);
    }

    public StatusKind ResultKind
    {
        get => _resultKind;
        private set => Set(ref _resultKind, value);
    }

    public void CancelPendingCheck() => _checkCts?.Cancel();

    private void InvalidateCheck()
    {
        _checkCts?.Cancel();
        _verifiedTestAgentflow = null;
        SetResult(null, StatusKind.None);
    }

    /// <summary>
    /// A remembered test ID belongs to the Base URL it was verified against: it is cleared while the Base URL points to
    /// another Flowise and comes back if the original Base URL is restored (unless the user typed something else).
    /// </summary>
    private void ReconcileTestAgentflow()
    {
        var current = FlowiseUrls.TryNormalizeBaseUrl(BaseUrlText, out var uri, out _) ? uri : null;
        if (_testBoundBaseUrl is not null && _testAgentflowText.Length > 0 && !TestAgentflow.SameBase(_testBoundBaseUrl, current))
        {
            _parkedTestAgentflow = (_testAgentflowText, _testBoundBaseUrl);
            SetTestAgentflowSilently(string.Empty, null);
        }
        else if (_parkedTestAgentflow is { } parked && _testAgentflowText.Length == 0 && TestAgentflow.SameBase(parked.BaseUrl, current))
        {
            _parkedTestAgentflow = null;
            SetTestAgentflowSilently(parked.Text, parked.BaseUrl);
        }
    }

    private void SetTestAgentflowSilently(string text, string? boundBaseUrl)
    {
        _testAgentflowText = text;
        _testBoundBaseUrl = boundBaseUrl;
        OnPropertyChanged(nameof(TestAgentflowText));
    }

    private void PasteTestAgentflow()
    {
        var text = ShellActions.ReadClipboardText();
        if (!string.IsNullOrWhiteSpace(text))
        {
            TestAgentflowText = text.Trim();
        }

        FocusRequested?.Invoke(SettingsField.TestAgentflow);
    }

    private void SetResult(string? text, StatusKind kind)
    {
        ResultText = text;
        ResultKind = kind;
    }

    private void Fail(string message, SettingsField field)
    {
        SetResult(message, StatusKind.Error);
        FocusRequested?.Invoke(field);
    }

    private bool TryReadInputs(out Uri baseUri, out string credential)
    {
        baseUri = null!;
        credential = CredentialRules.Normalize(CredentialText);
        if (!FlowiseUrls.TryNormalizeBaseUrl(BaseUrlText, out var uri, out var error))
        {
            Fail(error!, SettingsField.BaseUrl);
            return false;
        }

        if (credential.Length == 0)
        {
            Fail("Enter the API key or access token.", SettingsField.Credential);
            return false;
        }

        if (!CredentialRules.IsValid(credential))
        {
            Fail("The credential contains spaces or unsupported characters.", SettingsField.Credential);
            return false;
        }

        baseUri = uri!;
        return true;
    }

    private async Task ConnectAsync()
    {
        if (!TryReadInputs(out var baseUri, out var credential))
        {
            return;
        }

        var agentflow = FlowiseIds.ParseAgentflow(TestAgentflowText, baseUri);
        if (!agentflow.IsValid)
        {
            Fail(agentflow.Error == AgentflowInputError.Empty ? "Enter a Test Agentflow ID or URL." : agentflow.Message!, SettingsField.TestAgentflow);
            return;
        }

        using var cts = _checkCts = new CancellationTokenSource();
        IsChecking = true;
        SetResult("Checking…", StatusKind.None);
        try
        {
            using var client = new FlowiseClient(_services.Http, new FlowiseConnection(baseUri, credential));
            var result = await ConnectionVerifier.VerifyWithAgentflowAsync(client, agentflow.Id, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            SetResult(result.Message, result.IsSuccess ? StatusKind.Success : StatusKind.Error);
            if (result.IsSuccess)
            {
                _verifiedTestAgentflow = agentflow.Id;
                _services.MarkVerified(baseUri, credential);
            }
            else if (result.Status is ConnectionCheckStatus.InvalidCredentials or ConnectionCheckStatus.AccessDenied)
            {
                _services.MarkProblem(baseUri, credential, result.Message);
            }
        }
        catch (OperationCanceledException)
        {
            // Inputs changed or the dialog closed: the stale check is discarded.
        }
        finally
        {
            _checkCts = null;
            IsChecking = false;
        }
    }

    private void Save()
    {
        if (!TryReadInputs(out var baseUri, out var credential))
        {
            return;
        }

        try
        {
            _services.SaveConnection(baseUri, credential, TestAgentflowText, _verifiedTestAgentflow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            SetResult("Settings could not be saved to " + _services.SettingsStore.Directory + ".", StatusKind.Error);
            return;
        }

        CloseRequested?.Invoke(true);
    }
}
