using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using FlowiseTrace.Core;

namespace FlowiseTrace.App.Infrastructure;

public enum ConnectionState
{
    NotConfigured,
    Unverified,
    Verified,
    Problem,
}

/// <summary>
/// Process-wide state: saved settings, the shared HTTP handler, the executions folder and the in-memory connection
/// verification state (a saved configuration is never treated as verified until a request actually succeeds).
/// </summary>
public sealed class AppServices
{
    private string? _verifiedFingerprint;
    private string? _problemFingerprint;

    private AppServices(SettingsStore store, AppSettings settings, string executionsRoot)
    {
        SettingsStore = store;
        Settings = settings;
        ExecutionsRoot = executionsRoot;
    }

    public SettingsStore SettingsStore { get; }

    public AppSettings Settings { get; private set; }

    /// <summary>"executions" next to the actual EXE (not the current directory).</summary>
    public string ExecutionsRoot { get; }

    public string ApplicationDirectory => Path.GetDirectoryName(ExecutionsRoot)!;

    public HttpMessageHandler Http { get; } = FlowiseClient.CreateDefaultHandler();

    public string? ProblemMessage { get; private set; }

    public static AppServices Create()
    {
        var exeDirectory = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        var store = new SettingsStore(SettingsStore.DefaultDirectory);
        return new AppServices(store, store.Load(), Path.Combine(exeDirectory, "executions"));
    }

    public Uri? BaseUri => FlowiseUrls.TryNormalizeBaseUrl(Settings.BaseUrl, out var uri, out _) ? uri : null;

    public ExecutionFileStore CreateFileStore() => new(ExecutionsRoot);

    /// <summary>Decrypts the saved credential. Returns null with a user-facing message when not usable.</summary>
    public FlowiseConnection? TryCreateConnection(out string? error)
    {
        error = null;
        var baseUri = BaseUri;
        if (baseUri is null || string.IsNullOrEmpty(Settings.ProtectedCredential))
        {
            error = "Flowise connection is not configured. Open Settings (gear icon).";
            return null;
        }

        try
        {
            var credential = CredentialProtector.Unprotect(Settings.ProtectedCredential);
            if (!CredentialRules.IsValid(credential))
            {
                error = "The saved credential is not valid. Enter it again in Settings.";
                return null;
            }

            return new FlowiseConnection(baseUri, credential);
        }
        catch (CredentialDecryptionException ex)
        {
            error = ex.Message;
            return null;
        }
    }

    public string? TryReadSavedCredential(out string? error)
    {
        error = null;
        if (string.IsNullOrEmpty(Settings.ProtectedCredential))
        {
            return null;
        }

        try
        {
            return CredentialProtector.Unprotect(Settings.ProtectedCredential);
        }
        catch (CredentialDecryptionException ex)
        {
            error = ex.Message;
            return null;
        }
    }

    public void SaveConnection(Uri baseUri, string credential, string? testAgentflowText, Guid? verifiedTestAgentflow)
    {
        var updated = Settings.Clone();
        updated.BaseUrl = baseUri.ToString();
        updated.ProtectedCredential = CredentialProtector.Protect(credential);
        TestAgentflow.ApplyOnSave(updated, baseUri, testAgentflowText, verifiedTestAgentflow);
        SettingsStore.Save(updated);
        Settings = updated;
    }

    public void SaveBatchCount(int count)
    {
        if (count == Settings.BatchCount)
        {
            return;
        }

        var updated = Settings.Clone();
        updated.BatchCount = count;
        try
        {
            SettingsStore.Save(updated);
            Settings = updated;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Settings = updated; // Remembered for this session; persisting is best effort.
        }
    }

    public ConnectionState GetConnectionState()
    {
        var connection = TryCreateConnection(out var error);
        if (connection is null)
        {
            if (error is not null && BaseUri is not null && !string.IsNullOrEmpty(Settings.ProtectedCredential))
            {
                ProblemMessage = error;
                return ConnectionState.Problem;
            }

            return ConnectionState.NotConfigured;
        }

        var fingerprint = Fingerprint(connection.BaseUri, connection.Credential);
        if (fingerprint == _problemFingerprint)
        {
            return ConnectionState.Problem;
        }

        return fingerprint == _verifiedFingerprint ? ConnectionState.Verified : ConnectionState.Unverified;
    }

    public void MarkVerified(Uri baseUri, string credential)
    {
        _verifiedFingerprint = Fingerprint(baseUri, credential);
        _problemFingerprint = null;
        ProblemMessage = null;
    }

    public void MarkProblem(Uri baseUri, string credential, string message)
    {
        _problemFingerprint = Fingerprint(baseUri, credential);
        _verifiedFingerprint = null;
        ProblemMessage = message;
    }

    /// <summary>In-memory identity of a configuration; never persisted or displayed.</summary>
    public static string Fingerprint(Uri baseUri, string credential) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(baseUri + "\n" + credential)));
}
