using System.Net;
using System.Text.Json.Nodes;
using FlowiseTrace.Core;

namespace FlowiseTrace.Tests;

/// <summary>Single-execution file name: {HH-mm-ss}_{agentflow}_{executionId}.json and its fallbacks.</summary>
public sealed class SingleFileNameTests : IDisposable
{
    private static readonly Guid ExecutionId = Guid.Parse("11111111-2222-4333-8444-555555555555");
    private static readonly Guid Agentflow = FileStoreAndSingleTests.Agentflow;
    private static readonly DateTimeOffset Retrieved = new(2026, 12, 2, 18, 30, 15, TimeSpan.Zero);
    private const string Time = "18-17-29"; // createdDate of Synthetic.Execution, UTC
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string SingleDir => _temp.Combine("executions", "2026-10-05", "single");

    private (SingleExecutionExporter Exporter, FakeHandler Handler) Create(
        Func<JsonObject>? response = null, Func<HttpResponseMessage>? listing = null, string? root = null)
    {
        var handler = FileStoreAndSingleTests.SingleHandler(response ?? (() => Synthetic.Execution(ExecutionId, Agentflow)), listing);
        var store = new ExecutionFileStore(root ?? _temp.Combine("executions"), TimeZoneInfo.Utc);
        return (new SingleExecutionExporter(new FlowiseClient(handler, Synthetic.Connection()), store, NoDelay.Policy([]), () => Retrieved), handler);
    }

    [Fact]
    public async Task Name_ComesFromFilteredListingWithOneExtraRequest()
    {
        var source = Synthetic.Execution(ExecutionId, Agentflow);
        var (exporter, handler) = Create(() => source.DeepClone().AsObject(), () => FileStoreAndSingleTests.Listing(Agentflow, "Order Status Bot"));

        var result = await exporter.ExportAsync(ExecutionId, Token);

        Assert.Equal(Path.Combine(SingleDir, $"{Time}_Order-Status-Bot_{ExecutionId:D}.json"), result.FilePath);
        var requests = handler.Requests.ToArray();
        Assert.Equal(2, requests.Length);
        Assert.Equal($"/api/v1/executions/{ExecutionId:D}", requests[0].Uri.AbsolutePath);
        Assert.Equal("/api/v1/executions", requests[1].Uri.AbsolutePath);
        Assert.Equal($"?agentflowId={Agentflow:D}&page=1&limit=1", requests[1].Uri.Query);

        // The name only affects the file name: the saved JSON is exactly the normalized detail response.
        var expected = ExecutionNormalizer.Normalize(source.DeepClone().AsObject()).ToUtf8Json();
        Assert.Equal(expected, await File.ReadAllBytesAsync(result.FilePath, Token));
        Assert.Single(_temp.AllFiles());
    }

    [Fact]
    public async Task Name_FromDetailResponse_NeedsNoExtraRequest()
    {
        var detail = Synthetic.Execution(ExecutionId, Agentflow);
        detail["agentflow"] = new JsonObject { ["id"] = Agentflow.ToString("D"), ["name"] = "Агент поддержки" };
        var (exporter, handler) = Create(() => detail.DeepClone().AsObject());

        var result = await exporter.ExportAsync(ExecutionId, Token);

        Assert.Equal($"{Time}_Агент-поддержки_{ExecutionId:D}.json", Path.GetFileName(result.FilePath));
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task NameLookupError_FallsBackToAgentflowId_AndStillSaves(HttpStatusCode status)
    {
        var (exporter, handler) = Create(listing: () => Http.Status(status, "{\"message\":\"nope\"}"));

        var result = await exporter.ExportAsync(ExecutionId, Token);

        Assert.Equal($"{Time}_{Agentflow:D}_{ExecutionId:D}.json", Path.GetFileName(result.FilePath));
        Assert.Equal(2, handler.Requests.Count); // one lookup attempt, no retries
        Assert.Single(_temp.AllFiles());
    }

    [Theory]
    [InlineData("<html>login</html>")]
    [InlineData("{\"data\":[]}")]
    [InlineData("{\"data\":\"oops\"}")]
    [InlineData("not json")]
    public async Task NameLookupUnusableResponse_FallsBackToAgentflowId(string body)
    {
        var (exporter, _) = Create(listing: () => Http.Json(body));
        var result = await exporter.ExportAsync(ExecutionId, Token);
        Assert.Equal($"{Time}_{Agentflow:D}_{ExecutionId:D}.json", Path.GetFileName(result.FilePath));
    }

    [Fact]
    public async Task NameLookup_IgnoresItemOfAnotherAgentflow()
    {
        var (exporter, _) = Create(listing: () => FileStoreAndSingleTests.Listing(Guid.NewGuid(), "Someone Else"));
        var result = await exporter.ExportAsync(ExecutionId, Token);
        Assert.Equal($"{Time}_{Agentflow:D}_{ExecutionId:D}.json", Path.GetFileName(result.FilePath));
    }

    [Fact]
    public async Task NameLookup_ItemWithoutAgentflowName_FallsBackToAgentflowId()
    {
        var item = Synthetic.Execution(Synthetic.IdFor(1), Agentflow);
        var (exporter, _) = Create(listing: () => Http.Json(new JsonObject { ["data"] = new JsonArray(item), ["total"] = 1 }));
        var result = await exporter.ExportAsync(ExecutionId, Token);
        Assert.Equal($"{Time}_{Agentflow:D}_{ExecutionId:D}.json", Path.GetFileName(result.FilePath));
    }

    [Fact]
    public async Task WithoutAgentflowId_KeepsPreviousFormat_AndSkipsLookup()
    {
        var detail = Synthetic.Execution(ExecutionId, Agentflow);
        detail.Remove("agentflowId");
        var (exporter, handler) = Create(() => detail.DeepClone().AsObject());

        var result = await exporter.ExportAsync(ExecutionId, Token);

        Assert.Equal($"{Time}_{ExecutionId:D}.json", Path.GetFileName(result.FilePath));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task NonUuidAgentflowId_IsUsedSanitized_WithoutLookup()
    {
        var detail = Synthetic.Execution(ExecutionId, Agentflow);
        detail["agentflowId"] = "legacy/flow:42";
        var (exporter, handler) = Create(() => detail.DeepClone().AsObject());

        var result = await exporter.ExportAsync(ExecutionId, Token);

        Assert.Equal($"{Time}_legacy-flow-42_{ExecutionId:D}.json", Path.GetFileName(result.FilePath));
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("  Agent: <QA> / \"Prod\" | v2?*  ", "Agent-QA-Prod-v2")]
    [InlineData("..\\..\\Windows\\System32", "Windows-System32")]
    [InlineData("CON", "_CON")]
    [InlineData("Ünïcödé Ágent 東京", "Ünïcödé-Ágent-東京")]
    public async Task Name_IsSanitizedForWindows(string name, string expected)
    {
        var (exporter, _) = Create(listing: () => FileStoreAndSingleTests.Listing(Agentflow, name));
        var result = await exporter.ExportAsync(ExecutionId, Token);
        Assert.Equal($"{Time}_{expected}_{ExecutionId:D}.json", Path.GetFileName(result.FilePath));
        Assert.Equal(SingleDir, Path.GetDirectoryName(result.FilePath));
    }

    [Theory]
    [InlineData("🚀🚀")]
    [InlineData("???")]
    [InlineData("   ")]
    public async Task NameWithoutUsableCharacters_FallsBackToAgentflowId(string name)
    {
        var (exporter, _) = Create(listing: () => FileStoreAndSingleTests.Listing(Agentflow, name));
        var result = await exporter.ExportAsync(ExecutionId, Token);
        Assert.Equal($"{Time}_{Agentflow:D}_{ExecutionId:D}.json", Path.GetFileName(result.FilePath));
    }

    [Fact]
    public async Task LongName_IsShortenedTo40Characters_AndKeepsFullExecutionId()
    {
        var (exporter, _) = Create(listing: () => FileStoreAndSingleTests.Listing(Agentflow, "Customer Escalation Triage and Routing Assistant for EMEA Region"));
        var result = await exporter.ExportAsync(ExecutionId, Token);
        var name = Path.GetFileName(result.FilePath);
        Assert.Equal($"{Time}_Customer-Escalation-Triage-and-Routing-A_{ExecutionId:D}.json", name);
        Assert.EndsWith($"_{ExecutionId:D}.json", name);
    }

    [Fact]
    public async Task LongRoot_ShortensNameThenDropsIt_ThenFailsClearly()
    {
        // directory = root + "\2026-10-05\single" (18 chars); worst case adds time, id, "_v9999", ".json" and the temp suffix.
        string Root(int directoryLength) => Path.Combine(_temp.Path, new string('r', directoryLength - 18 - _temp.Path.Length - 1));

        var shortened = await Create(root: Root(178)).Exporter.ExportAsync(ExecutionId, Token);
        Assert.Equal($"{Time}_Support-Ag_{ExecutionId:D}.json", Path.GetFileName(shortened.FilePath));
        Assert.True(shortened.FilePath.Length + 6 + 13 <= ExecutionFileStore.MaxPathLength);

        var dropped = await Create(root: Root(182)).Exporter.ExportAsync(ExecutionId, Token);
        Assert.Equal($"{Time}_{ExecutionId:D}.json", Path.GetFileName(dropped.FilePath));

        var ex = await Assert.ThrowsAsync<ExportFileException>(() => Create(root: Root(190)).Exporter.ExportAsync(ExecutionId, Token));
        Assert.Equal(ExportFileErrorKind.PathTooLong, ex.Kind);
    }

    [Fact]
    public async Task ReExport_ReusesIdenticalFileSavedInPreviousFormat_WithoutRenaming()
    {
        var source = Synthetic.Execution(ExecutionId, Agentflow);
        var legacy = Path.Combine(SingleDir, $"{Time}_{ExecutionId:D}.json");
        Directory.CreateDirectory(SingleDir);
        await File.WriteAllBytesAsync(legacy, ExecutionNormalizer.Normalize(source.DeepClone().AsObject()).ToUtf8Json(), Token);

        var result = await Create(() => source.DeepClone().AsObject()).Exporter.ExportAsync(ExecutionId, Token);

        Assert.True(result.Reused);
        Assert.Equal(legacy, result.FilePath);
        Assert.Single(_temp.AllFiles());
    }

    [Fact]
    public async Task ReExport_ChangedContent_AddsNextVersionInNewFormat_AndKeepsOldFile()
    {
        var legacy = Path.Combine(SingleDir, $"{Time}_{ExecutionId:D}.json");
        Directory.CreateDirectory(SingleDir);
        await File.WriteAllTextAsync(legacy, "{\"old\":true}\n", Token);
        var state = "INPROGRESS";
        var (exporter, _) = Create(() => Synthetic.Execution(ExecutionId, Agentflow, state: state));

        var second = await exporter.ExportAsync(ExecutionId, Token);
        state = "FINISHED";
        var third = await exporter.ExportAsync(ExecutionId, Token);
        state = "INPROGRESS";
        var again = await exporter.ExportAsync(ExecutionId, Token);

        Assert.Equal($"{Time}_Support-Agent_{ExecutionId:D}_v2.json", Path.GetFileName(second.FilePath));
        Assert.Equal($"{Time}_Support-Agent_{ExecutionId:D}_v3.json", Path.GetFileName(third.FilePath));
        Assert.True(again.Reused);
        Assert.Equal(second.FilePath, again.FilePath);
        Assert.Equal("{\"old\":true}\n", await File.ReadAllTextAsync(legacy, Token));
        Assert.Equal(3, _temp.AllFiles().Length);
    }

    [Fact]
    public async Task ReExport_AfterAgentflowRename_ReusesExistingFile()
    {
        var source = Synthetic.Execution(ExecutionId, Agentflow);
        var name = "Old Name";
        var (exporter, _) = Create(() => source.DeepClone().AsObject(), () => FileStoreAndSingleTests.Listing(Agentflow, name));

        var first = await exporter.ExportAsync(ExecutionId, Token);
        name = "New Name";
        var second = await exporter.ExportAsync(ExecutionId, Token);

        Assert.True(second.Reused);
        Assert.Equal(first.FilePath, second.FilePath);
        Assert.Single(_temp.AllFiles());
    }

    [Fact]
    public async Task CancellationDuringNameLookup_SavesNothing()
    {
        using var cts = new CancellationTokenSource();
        var handler = new FakeHandler(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/api/v1/executions", StringComparison.Ordinal))
            {
                await cts.CancelAsync();
                await Task.Delay(Timeout.Infinite, token);
            }

            return Http.Json(Synthetic.Execution(ExecutionId, Agentflow));
        });
        var exporter = new SingleExecutionExporter(new FlowiseClient(handler, Synthetic.Connection()),
            new ExecutionFileStore(_temp.Combine("executions"), TimeZoneInfo.Utc), NoDelay.Policy([]), () => Retrieved);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => exporter.ExportAsync(ExecutionId, cts.Token));
        Assert.Empty(_temp.AllFiles());
    }

    [Fact]
    public async Task LegacyOverload_WithoutName_UsesAgentflowId()
    {
        var store = new ExecutionFileStore(_temp.Combine("executions"), TimeZoneInfo.Utc);
        var saved = await store.SaveSingleAsync(ExecutionNormalizer.Normalize(Synthetic.Execution(ExecutionId, Agentflow)), ExecutionId, Retrieved, Token);
        Assert.Equal($"{Time}_{Agentflow:D}_{ExecutionId:D}.json", Path.GetFileName(saved.FilePath));
    }
}
