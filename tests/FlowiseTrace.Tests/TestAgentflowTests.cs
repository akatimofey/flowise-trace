using System.Text;
using FlowiseTrace.Core;

namespace FlowiseTrace.Tests;

/// <summary>Settings "Test Agentflow ID or URL": persistence, binding to the Base URL and pre-filling.</summary>
public sealed class TestAgentflowTests : IDisposable
{
    private const string Saved = "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee";
    private const string Other = "12345678-90ab-4cde-8f01-23456789abcd";
    private static readonly Uri Base = new("https://flowise.test.example/");
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static AppSettings SavedFor(string baseUrl) => new()
    {
        BaseUrl = baseUrl,
        TestAgentflowId = Saved,
        TestAgentflowBaseUrl = baseUrl,
    };

    [Fact]
    public void SettingsStore_RoundTripsTestAgentflow_WithoutSecrets()
    {
        var store = new SettingsStore(_temp.Path);
        store.Save(new AppSettings { BaseUrl = Base.ToString(), TestAgentflowId = Saved, TestAgentflowBaseUrl = Base.ToString(), BatchCount = 25 });

        var loaded = store.Load();

        Assert.Equal(Saved, loaded.TestAgentflowId);
        Assert.Equal(Base.ToString(), loaded.TestAgentflowBaseUrl);
        Assert.Equal(25, loaded.BatchCount);
        var json = File.ReadAllText(store.FilePath, Encoding.UTF8);
        Assert.Contains("\"TestAgentflowId\"", json);
    }

    [Theory]
    [InlineData("not-a-uuid", "https://flowise.test.example/")]
    [InlineData(Saved, "ftp://flowise.test.example/")]
    [InlineData(Saved, null)]
    [InlineData(null, "https://flowise.test.example/")]
    public void SettingsStore_DropsUnusableTestAgentflow(string? id, string? baseUrl)
    {
        var store = new SettingsStore(_temp.Path);
        store.Save(new AppSettings { BaseUrl = Base.ToString(), TestAgentflowId = id, TestAgentflowBaseUrl = baseUrl });

        var loaded = store.Load();

        Assert.Null(loaded.TestAgentflowId);
        Assert.Null(loaded.TestAgentflowBaseUrl);
        Assert.Equal(Base.ToString(), loaded.BaseUrl);
    }

    [Fact]
    public void SettingsWithoutTestAgentflow_LoadAsBefore()
    {
        File.WriteAllText(Path.Combine(_temp.Path, "settings.json"), "{\"BaseUrl\":\"https://flowise.test.example/\",\"BatchCount\":7}");
        var loaded = new SettingsStore(_temp.Path).Load();
        Assert.Null(loaded.TestAgentflowId);
        Assert.Equal(7, loaded.BatchCount);
    }

    [Theory]
    [InlineData("https://flowise.test.example/", "https://flowise.test.example", true)]
    [InlineData("https://flowise.test.example/", "https://FLOWISE.test.example/", true)]
    [InlineData("https://flowise.test.example/", "https://flowise.test.example/api/v1", true)]
    [InlineData("https://flowise.test.example/", "https://other.test.example/", false)]
    [InlineData("https://flowise.test.example/", "https://flowise.test.example:8443/", false)]
    [InlineData("https://flowise.test.example/", "https://flowise.test.example/tenant/", false)]
    [InlineData("https://flowise.test.example/tenant/", "https://flowise.test.example/tenant", true)]
    [InlineData(null, "https://flowise.test.example/", false)]
    public void SameBase_ComparesOriginAndPathPrefix(string? saved, string current, bool expected)
    {
        Assert.True(FlowiseUrls.TryNormalizeBaseUrl(current, out var uri, out _));
        Assert.Equal(expected, TestAgentflow.SameBase(saved, uri));
    }

    [Fact]
    public void SameBase_IsFalseWithoutCurrentBaseUrl() => Assert.False(TestAgentflow.SameBase(Base.ToString(), null));

    [Fact]
    public void InitialText_UsesSavedIdForSameBaseUrl_BeforeMainWindowValue()
    {
        var text = TestAgentflow.InitialText(SavedFor(Base.ToString()), Base, Other);
        Assert.Equal(Saved, text);
    }

    [Fact]
    public void InitialText_IgnoresSavedIdOfAnotherBaseUrl()
    {
        var settings = SavedFor("https://old.test.example/");
        Assert.Equal(string.Empty, TestAgentflow.InitialText(settings, Base, null));
        Assert.Equal(Other, TestAgentflow.InitialText(settings, Base, Other));
    }

    [Theory]
    [InlineData(Other, Other)]
    [InlineData("  " + Other + "  ", Other)]
    [InlineData("https://flowise.test.example/v2/agentcanvas/" + Other, "https://flowise.test.example/v2/agentcanvas/" + Other)]
    [InlineData("https://elsewhere.test.example/v2/agentcanvas/" + Other, "")]
    [InlineData("https://flowise.test.example/canvas/" + Other, "")]
    [InlineData("not an id", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void InitialText_FallsBackToValidMainWindowValueOfSameFlowise(string? batchText, string expected)
    {
        Assert.Equal(expected, TestAgentflow.InitialText(new AppSettings { BaseUrl = Base.ToString() }, Base, batchText));
    }

    [Fact]
    public void InitialText_WithoutBaseUrl_AcceptsOnlyPlainIds()
    {
        var settings = new AppSettings();
        Assert.Equal(Other, TestAgentflow.InitialText(settings, null, Other));
        Assert.Equal(string.Empty, TestAgentflow.InitialText(settings, null, "https://flowise.test.example/v2/agentcanvas/" + Other));
    }

    [Fact]
    public void ApplyOnSave_StoresVerifiedIdWithItsBaseUrl()
    {
        var target = new AppSettings();
        TestAgentflow.ApplyOnSave(target, Base, "https://flowise.test.example/v2/agentcanvas/" + Other, Guid.Parse(Other));
        Assert.Equal(Other, target.TestAgentflowId);
        Assert.Equal(Base.ToString(), target.TestAgentflowBaseUrl);
    }

    [Fact]
    public void ApplyOnSave_UnverifiedChangeKeepsLastVerifiedIdForSameBaseUrl()
    {
        var target = SavedFor(Base.ToString());
        TestAgentflow.ApplyOnSave(target, Base, Other, verifiedId: null);
        Assert.Equal(Saved, target.TestAgentflowId);
    }

    [Fact]
    public void ApplyOnSave_NewBaseUrlDropsIncompatibleId()
    {
        var target = SavedFor("https://old.test.example/");
        TestAgentflow.ApplyOnSave(target, Base, Saved, verifiedId: null);
        Assert.Null(target.TestAgentflowId);
        Assert.Null(target.TestAgentflowBaseUrl);
    }

    [Fact]
    public void ApplyOnSave_EmptiedFieldClearsId()
    {
        var target = SavedFor(Base.ToString());
        TestAgentflow.ApplyOnSave(target, Base, "  ", verifiedId: null);
        Assert.Null(target.TestAgentflowId);
    }

    [Fact]
    public async Task Connect_UsesOnlyTheAgentflowFilteredListWithLimitOne_AndWritesNothing()
    {
        var handler = new FakeHandler(_ => Http.Json("{\"data\":[],\"total\":0}"));
        using var client = new FlowiseClient(handler, Synthetic.Connection());
        var parsed = FlowiseIds.ParseAgentflow("https://flowise.test.example/v2/agentcanvas/" + Other, Synthetic.BaseUri);

        var result = await ConnectionVerifier.VerifyWithAgentflowAsync(client, parsed.Id, TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        var request = Assert.Single(handler.Requests);
        Assert.Equal($"https://flowise.test.example/api/v1/executions?agentflowId={Other}&page=1&limit=1", request.Uri.ToString());
        Assert.Empty(Directory.GetFileSystemEntries(_temp.Path));
    }
}
