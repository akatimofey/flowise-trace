using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FlowiseTrace.Core;

/// <summary>Persisted settings. The credential is stored only as a DPAPI (CurrentUser) blob.</summary>
public sealed class AppSettings
{
    public const int DefaultBatchCount = 10;
    public const int MaxBatchCount = 10_000;

    public string? BaseUrl { get; set; }

    /// <summary>Base64 of the DPAPI-protected credential; never the plaintext.</summary>
    public string? ProtectedCredential { get; set; }

    public int BatchCount { get; set; } = DefaultBatchCount;

    /// <summary>Last Agentflow ID that passed Connect; used only by Connect, never to limit exports. Not secret.</summary>
    public string? TestAgentflowId { get; set; }

    /// <summary>The normalized Base URL <see cref="TestAgentflowId"/> was verified against.</summary>
    public string? TestAgentflowBaseUrl { get; set; }

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}

/// <summary>
/// Rules for the Settings "Test Agentflow ID or URL" field. The ID is remembered together with the Flowise Base URL it
/// was verified against and is offered only for that same Flowise.
/// </summary>
public static class TestAgentflow
{
    /// <summary>True when <paramref name="savedBaseUrl"/> denotes the same Flowise (origin and path prefix) as <paramref name="baseUri"/>.</summary>
    public static bool SameBase(string? savedBaseUrl, Uri? baseUri) =>
        baseUri is not null
        && FlowiseUrls.TryNormalizeBaseUrl(savedBaseUrl, out var saved, out _)
        && FlowiseUrls.SameOrigin(saved!, baseUri)
        && string.Equals(saved!.AbsolutePath, baseUri.AbsolutePath, StringComparison.Ordinal);

    /// <summary>
    /// Text shown when Settings opens: the saved test ID when it belongs to <paramref name="baseUri"/>; otherwise a valid
    /// Agentflow ID or canvas URL of the same Flowise taken from the main window's batch field; otherwise empty.
    /// </summary>
    public static string InitialText(AppSettings settings, Uri? baseUri, string? batchText)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (FlowiseIds.TryParseUuid(settings.TestAgentflowId, out var saved) && SameBase(settings.TestAgentflowBaseUrl, baseUri))
        {
            return saved.ToString("D");
        }

        return FlowiseIds.ParseAgentflow(batchText, baseUri).IsValid ? batchText!.Trim() : string.Empty;
    }

    /// <summary>
    /// Updates <paramref name="target"/> on Save. A test ID verified by Connect for the saved values is stored with its
    /// Base URL; an emptied field clears it; otherwise the previously verified ID is kept while it still belongs to
    /// <paramref name="baseUri"/> and dropped when the Base URL changed to another Flowise.
    /// </summary>
    public static void ApplyOnSave(AppSettings target, Uri baseUri, string? fieldText, Guid? verifiedId)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(baseUri);
        if (verifiedId is { } id)
        {
            target.TestAgentflowId = id.ToString("D");
            target.TestAgentflowBaseUrl = baseUri.ToString();
        }
        else if (string.IsNullOrWhiteSpace(fieldText) || !SameBase(target.TestAgentflowBaseUrl, baseUri))
        {
            target.TestAgentflowId = null;
            target.TestAgentflowBaseUrl = null;
        }
    }

    internal static void Sanitize(AppSettings settings)
    {
        if (!FlowiseIds.TryParseUuid(settings.TestAgentflowId, out _)
            || !FlowiseUrls.TryNormalizeBaseUrl(settings.TestAgentflowBaseUrl, out _, out _))
        {
            settings.TestAgentflowId = null;
            settings.TestAgentflowBaseUrl = null;
        }
    }
}

/// <summary>Reads and writes %LOCALAPPDATA%\FlowiseTrace\settings.json atomically.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public SettingsStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory = directory;
    }

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlowiseTrace");

    public string Directory { get; }

    public string FilePath => Path.Combine(Directory, "settings.json");

    /// <summary>Returns defaults when the file is missing or unreadable (a corrupt file is left in place, not deleted).</summary>
    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return new AppSettings();
            }

            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath, Encoding.UTF8), JsonOptions) ?? new AppSettings();
            if (settings.BatchCount is < 1 or > AppSettings.MaxBatchCount)
            {
                settings.BatchCount = AppSettings.DefaultBatchCount;
            }

            TestAgentflow.Sanitize(settings);
            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        System.IO.Directory.CreateDirectory(Directory);
        var temp = FilePath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, JsonOptions), new UTF8Encoding(false));
            File.Move(temp, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }
}

/// <summary>Windows DPAPI protection of the credential, CurrentUser scope with an application-specific entropy.</summary>
public static class CredentialProtector
{
    private static readonly byte[] Entropy = "FlowiseTrace.Credential.v1"u8.ToArray();

    public static string Protect(string credential)
    {
        ArgumentException.ThrowIfNullOrEmpty(credential);
        var plain = Encoding.UTF8.GetBytes(credential);
        try
        {
            return Convert.ToBase64String(ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <exception cref="CredentialDecryptionException">The blob is corrupt or was protected by another Windows user.</exception>
    public static string Unprotect(string protectedCredential)
    {
        try
        {
            var plain = ProtectedData.Unprotect(Convert.FromBase64String(protectedCredential), Entropy, DataProtectionScope.CurrentUser);
            try
            {
                return Encoding.UTF8.GetString(plain);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            throw new CredentialDecryptionException("The saved credential could not be decrypted. Enter it again in Settings.", ex);
        }
    }
}

public static class CredentialRules
{
    public const int MaxLength = 8192;

    /// <summary>Trims whitespace and a pasted "Bearer " prefix.</summary>
    public static string Normalize(string? raw)
    {
        var value = raw?.Trim() ?? string.Empty;
        if (value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            value = value["Bearer ".Length..].Trim();
        }

        return value;
    }

    /// <summary>Printable ASCII without spaces (token68-compatible), so the value is safe in HTTP headers.</summary>
    public static bool IsValid(string? credential) =>
        !string.IsNullOrEmpty(credential)
        && credential.Length <= MaxLength
        && credential.All(c => c is >= '!' and <= '~');
}
