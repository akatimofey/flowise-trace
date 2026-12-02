using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FlowiseTrace.Core;

namespace FlowiseTrace.Tests;

public sealed class SettingsAndConnectionTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Credential_RoundTripsThroughDpapi()
    {
        var secret = "flowise-api-key-" + Guid.NewGuid().ToString("N");
        var blob = CredentialProtector.Protect(secret);
        Assert.DoesNotContain(secret, blob);
        Assert.Equal(secret, CredentialProtector.Unprotect(blob));
    }

    [Fact]
    public void SettingsFile_NeverContainsPlaintextCredential()
    {
        var secret = "plain-secret-" + Guid.NewGuid().ToString("N");
        var store = new SettingsStore(_temp.Path);
        store.Save(new AppSettings
        {
            BaseUrl = "https://flowise.example.com/",
            ProtectedCredential = CredentialProtector.Protect(secret),
            BatchCount = 20,
        });

        var bytes = File.ReadAllBytes(store.FilePath);
        Assert.DoesNotContain(secret, Encoding.UTF8.GetString(bytes));
        Assert.DoesNotContain(secret, Encoding.Unicode.GetString(bytes));
        Assert.Single(Directory.GetFiles(_temp.Path)); // no temp files left

        var loaded = store.Load();
        Assert.Equal("https://flowise.example.com/", loaded.BaseUrl);
        Assert.Equal(20, loaded.BatchCount);
        Assert.Equal(secret, CredentialProtector.Unprotect(loaded.ProtectedCredential!));
    }

    [Fact]
    public void TamperedCredential_RaisesDecryptionFailure()
    {
        var blob = Convert.FromBase64String(CredentialProtector.Protect("abc"));
        blob[^1] ^= 0xFF;
        var ex = Assert.Throws<CredentialDecryptionException>(() => CredentialProtector.Unprotect(Convert.ToBase64String(blob)));
        Assert.DoesNotContain("abc", ex.Message);
        Assert.Throws<CredentialDecryptionException>(() => CredentialProtector.Unprotect("not base64 !!"));
    }

    [Fact]
    public void MissingOrCorruptSettings_FallBackToDefaults()
    {
        var store = new SettingsStore(_temp.Path);
        Assert.Equal(AppSettings.DefaultBatchCount, store.Load().BatchCount);
        File.WriteAllText(store.FilePath, "{ corrupt");
        var loaded = store.Load();
        Assert.Null(loaded.BaseUrl);
        Assert.True(File.Exists(store.FilePath), "a corrupt file is not deleted");
        File.WriteAllText(store.FilePath, "{\"BatchCount\": -5}");
        Assert.Equal(AppSettings.DefaultBatchCount, store.Load().BatchCount);
    }

    [Fact]
    public void DefaultSettingsDirectory_IsUnderLocalAppData()
    {
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlowiseTrace"),
            SettingsStore.DefaultDirectory);
    }

    [Theory]
    [InlineData("  abc123  ", "abc123")]
    [InlineData("Bearer abc123", "abc123")]
    [InlineData("bearer   abc123 ", "abc123")]
    public void CredentialRules_Normalize(string raw, string expected) => Assert.Equal(expected, CredentialRules.Normalize(raw));

    [Fact]
    public async Task Connect_WithAgentflow_UsesFilteredListWithLimitOne()
    {
        var agentflow = Guid.NewGuid();
        var handler = new FakeHandler(_ => Http.Json(new JsonObject { ["data"] = new JsonArray(), ["total"] = 0 }));
        var result = await ConnectionVerifier.VerifyWithAgentflowAsync(new FlowiseClient(handler, Synthetic.Connection()), agentflow, Token);

        Assert.True(result.IsSuccess);
        Assert.Equal("Connection successful", result.Message);
        var request = Assert.Single(handler.Requests);
        Assert.Equal($"?agentflowId={agentflow:D}&page=1&limit=1", request.Uri.Query);
        Assert.Empty(_temp.AllFiles());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, ConnectionCheckStatus.InvalidCredentials, "Invalid credentials")]
    [InlineData(HttpStatusCode.Forbidden, ConnectionCheckStatus.AccessDenied, "Execution access denied")]
    [InlineData(HttpStatusCode.NotFound, ConnectionCheckStatus.Failed, "Connection failed")]
    [InlineData(HttpStatusCode.BadGateway, ConnectionCheckStatus.Failed, "Connection failed")]
    [InlineData(HttpStatusCode.Redirect, ConnectionCheckStatus.Failed, "Connection failed")]
    public async Task Connect_MapsFailures(HttpStatusCode status, ConnectionCheckStatus expected, string prefix)
    {
        var handler = new FakeHandler(_ => Http.Status(status));
        var result = await ConnectionVerifier.VerifyWithAgentflowAsync(new FlowiseClient(handler, Synthetic.Connection()), Guid.NewGuid(), Token);
        Assert.Equal(expected, result.Status);
        Assert.StartsWith(prefix, result.Message);
        Assert.Single(handler.Requests); // no automatic series of auth variants
    }

    [Fact]
    public async Task Connect_WithExecution_TreatsNotFoundAsAccessConfirmed()
    {
        var handler = new FakeHandler(_ => Http.Status(HttpStatusCode.InternalServerError, "{\"message\":\"Execution 1 not found\"}"));
        var result = await ConnectionVerifier.VerifyWithExecutionAsync(new FlowiseClient(handler, Synthetic.Connection()), Guid.NewGuid(), Token);
        Assert.True(result.IsSuccess);
        Assert.Contains("not found", result.Message);
    }
}
