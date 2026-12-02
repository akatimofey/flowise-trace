using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FlowiseTrace.Core;

namespace FlowiseTrace.Tests;

public sealed class FileStoreAndSingleTests : IDisposable
{
    private static readonly Guid ExecutionId = Guid.Parse("11111111-2222-4333-8444-555555555555");
    internal static readonly Guid Agentflow = Guid.Parse("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee");
    private static readonly DateTimeOffset Retrieved = new(2026, 12, 2, 18, 30, 15, TimeSpan.Zero);
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ExecutionFileStore Store(TimeZoneInfo? zone = null) => new(_temp.Combine("executions"), zone ?? TimeZoneInfo.Utc);

    private SingleExecutionExporter Single(Func<JsonObject> response, ExecutionFileStore? store = null) =>
        new(new FlowiseClient(SingleHandler(response), Synthetic.Connection()), store ?? Store(), NoDelay.Policy([]), () => Retrieved);

    /// <summary>Detail requests get <paramref name="response"/>; the agentflow-name lookup gets <paramref name="listing"/>.</summary>
    internal static FakeHandler SingleHandler(Func<JsonObject> response, Func<HttpResponseMessage>? listing = null) =>
        new(request => request.RequestUri!.AbsolutePath.EndsWith("/api/v1/executions", StringComparison.Ordinal)
            ? (listing ?? (() => Listing(Agentflow, "Support Agent")))()
            : Http.Json(response()));

    internal static HttpResponseMessage Listing(Guid agentflowId, string agentflowName) =>
        Http.Json(new JsonObject { ["data"] = new JsonArray(Synthetic.ListItem(Synthetic.IdFor(1), agentflowId, agentflowName)), ["total"] = 1 });

    [Fact]
    public async Task Single_SavesOneFileByCreationDateInLocalTime()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+3", TimeSpan.FromHours(3), "UTC+3", "UTC+3");
        var exporter = Single(() => Synthetic.Execution(ExecutionId, Agentflow, createdDate: "2026-10-05T22:17:29.182Z"), Store(zone));

        var result = await exporter.ExportAsync(ExecutionId, Token);

        Assert.Equal(_temp.Combine("executions", "2026-10-06", "single", $"01-17-29_Support-Agent_{ExecutionId:D}.json"), result.FilePath);
        Assert.False(result.Reused);
        Assert.Equal("FINISHED", result.State);
        Assert.Equal(3, result.EntryCount);
        Assert.Single(_temp.AllFiles());
        var saved = Synthetic.ReadJsonFile(result.FilePath);
        Assert.IsType<JsonArray>(saved["executionData"]);
    }

    [Fact]
    public async Task Single_WithoutCreationDate_UsesRetrievalDate()
    {
        var execution = Synthetic.Execution(ExecutionId, Agentflow);
        execution.Remove("createdDate");
        var result = await Single(() => execution.DeepClone().AsObject()).ExportAsync(ExecutionId, Token);
        Assert.Equal(_temp.Combine("executions", "2026-12-02", "single", $"18-30-15_Support-Agent_{ExecutionId:D}.json"), result.FilePath);
    }

    [Fact]
    public async Task Single_IdenticalContentReusesExistingFile()
    {
        var execution = Synthetic.Execution(ExecutionId, Agentflow);
        var exporter = Single(() => execution.DeepClone().AsObject());

        var first = await exporter.ExportAsync(ExecutionId, Token);
        var stamp = File.GetLastWriteTimeUtc(first.FilePath);
        var second = await exporter.ExportAsync(ExecutionId, Token);

        Assert.True(second.Reused);
        Assert.Equal(first.FilePath, second.FilePath);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(second.FilePath));
        Assert.Single(_temp.AllFiles());
    }

    [Fact]
    public async Task Single_ChangedContentCreatesNewVersionWithoutOverwriting()
    {
        var state = "INPROGRESS";
        var exporter = Single(() => Synthetic.Execution(ExecutionId, Agentflow, state: state));

        var first = await exporter.ExportAsync(ExecutionId, Token);
        var firstBytes = await File.ReadAllBytesAsync(first.FilePath, Token);
        state = "FINISHED";
        var second = await exporter.ExportAsync(ExecutionId, Token);
        state = "STOPPED";
        var third = await exporter.ExportAsync(ExecutionId, Token);

        Assert.EndsWith($"_{ExecutionId:D}.json", first.FilePath);
        Assert.EndsWith($"_{ExecutionId:D}_v2.json", second.FilePath);
        Assert.EndsWith($"_{ExecutionId:D}_v3.json", third.FilePath);
        Assert.Equal(firstBytes, await File.ReadAllBytesAsync(first.FilePath, Token));
        Assert.Equal(3, _temp.AllFiles().Length);

        state = "FINISHED";
        var again = await exporter.ExportAsync(ExecutionId, Token);
        Assert.True(again.Reused);
        Assert.Equal(second.FilePath, again.FilePath);
    }

    [Fact]
    public async Task Single_DifferentIdInResponseIsNotSaved()
    {
        var exporter = Single(() => Synthetic.Execution(Guid.NewGuid(), Agentflow));
        await Assert.ThrowsAsync<ExecutionValidationException>(() => exporter.ExportAsync(ExecutionId, Token));
        Assert.Empty(_temp.AllFiles());
    }

    [Fact]
    public async Task Single_MissingExecutionCreatesNothing()
    {
        var exporter = new SingleExecutionExporter(
            new FlowiseClient(new FakeHandler(_ => Http.Status(HttpStatusCode.NotFound)), Synthetic.Connection()), Store(), NoDelay.Policy([]));
        var ex = await Assert.ThrowsAsync<FlowiseApiException>(() => exporter.ExportAsync(ExecutionId, Token));
        Assert.Equal(FlowiseErrorKind.NotFound, ex.Kind);
        Assert.Empty(_temp.AllFiles());
    }

    [Fact]
    public async Task Single_MalformedExecutionDataIsSavedWithWarning()
    {
        var exporter = Single(() => Synthetic.Execution(ExecutionId, Agentflow, executionData: JsonValue.Create("[broken")));
        var result = await exporter.ExportAsync(ExecutionId, Token);
        Assert.NotNull(result.Warning);
        Assert.Null(result.EntryCount);
        Assert.Equal("[broken", Synthetic.ReadJsonFile(result.FilePath)["executionData"]!.GetValue<string>());
    }

    [Fact]
    public async Task Single_CancellationLeavesNoTempFile()
    {
        using var cts = new CancellationTokenSource();
        var store = Store();
        var execution = ExecutionNormalizer.Normalize(Synthetic.Execution(ExecutionId, Agentflow));
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveSingleAsync(execution, ExecutionId, Retrieved, cts.Token));
        Assert.Empty(_temp.AllFiles());
    }

    [Fact]
    public async Task AtomicWrite_NeverOverwritesAndLeavesNoTemp()
    {
        var path = _temp.Combine("file.json");
        await File.WriteAllTextAsync(path, "original", Token);
        Assert.False(await AtomicFile.TryWriteNewAsync(path, Encoding.UTF8.GetBytes("new"), Token));
        Assert.Equal("original", await File.ReadAllTextAsync(path, Token));

        var fresh = _temp.Combine("fresh.json");
        Assert.True(await AtomicFile.TryWriteNewAsync(fresh, Encoding.UTF8.GetBytes("{}"), Token));
        Assert.Equal("{}", await File.ReadAllTextAsync(fresh, Token));
        Assert.DoesNotContain(_temp.AllFiles(), f => f.EndsWith(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public void UnwritableFolder_IsReportedClearly()
    {
        var blocker = _temp.Combine("not-a-folder");
        File.WriteAllText(blocker, "x");
        var store = new ExecutionFileStore(Path.Combine(blocker, "executions"));
        var ex = Assert.Throws<ExportFileException>(store.EnsureWritable);
        Assert.Equal(ExportFileErrorKind.Unwritable, ex.Kind);
        Assert.Contains("Cannot write to", ex.Message);
    }

    [Fact]
    public async Task Batch_UnwritableFolder_FailsBeforeAnyRequest()
    {
        var blocker = _temp.Combine("blocker");
        File.WriteAllText(blocker, "x");
        var handler = new FakeHandler(_ => Http.Status(HttpStatusCode.OK));
        var exporter = new BatchExecutionExporter(new FlowiseClient(handler, Synthetic.Connection()),
            new ExecutionFileStore(Path.Combine(blocker, "executions")), NoDelay.Policy([]));
        await Assert.ThrowsAsync<ExportFileException>(() => exporter.ExportAsync(Agentflow, 5, null, Token));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void EnsureUnderRoot_RejectsTraversal()
    {
        var store = Store();
        Assert.Throws<ExportFileException>(() => store.EnsureUnderRoot(Path.Combine(store.Root, "..", "outside.json")));
        Assert.Throws<ExportFileException>(() => store.EnsureUnderRoot(Path.Combine(store.Root + "-sibling", "x.json")));
        store.EnsureUnderRoot(Path.Combine(store.Root, "2026-12-02", "x.json"));
    }

    [Theory]
    [InlineData("Support Agent", "Support-Agent")]
    [InlineData("  ..\\..\\evil  ", "evil")]
    [InlineData("a/b:c*d?e\"f<g>h|i", "a-b-c-d-e-f-g-h-i")]
    [InlineData("CON", "_CON")]
    [InlineData("nul", "_nul")]
    [InlineData("COM1", "_COM1")]
    [InlineData("LPT9.txt", "_LPT9.txt")]
    [InlineData("Агент поддержки", "Агент-поддержки")]
    [InlineData("name...", "name")]
    [InlineData("\t\r\n", "")]
    [InlineData("🚀🚀", "")]
    public void SanitizeSegment_ProducesSafeNames(string input, string expected) =>
        Assert.Equal(expected, ExecutionFileStore.SanitizeSegment(input, 40));

    [Fact]
    public void SanitizeSegment_LimitsLength()
    {
        var name = ExecutionFileStore.SanitizeSegment(new string('a', 100) + " tail", 40);
        Assert.Equal(40, name.Length);
    }

    [Fact]
    public void LongRoot_ShortensNameOrFailsClearly()
    {
        // Root of 150 characters leaves room for a shortened agent name only.
        var deep = Path.Combine(_temp.Path, new string('d', 150 - _temp.Path.Length - 1));
        var store = new ExecutionFileStore(deep, TimeZoneInfo.Utc);
        var folder = store.CreateBatchFolder(Retrieved, new string('n', 80), Agentflow, 20);
        var name = Path.GetFileName(folder.PlannedPath);
        Assert.InRange(name.Length, "18-30-15__20".Length + 8, "18-30-15__20".Length + 39);
        Assert.True(folder.PlannedPath.Length + 3 + 1 + 3 + 1 + 36 + 5 + 13 <= ExecutionFileStore.MaxPathLength);

        var tooDeep = new ExecutionFileStore(Path.Combine(_temp.Path, new string('d', 200 - _temp.Path.Length - 1)), TimeZoneInfo.Utc);
        var ex = Assert.Throws<ExportFileException>(() => tooDeep.CreateBatchFolder(Retrieved, "agent", Agentflow, 20));
        Assert.Equal(ExportFileErrorKind.PathTooLong, ex.Kind);
    }

    [Fact]
    public async Task BatchFolder_IsCreatedOnlyOnFirstWrite()
    {
        var store = Store();
        var folder = store.CreateBatchFolder(Retrieved, "Agent", Agentflow, 10);
        Assert.Null(folder.CreatedPath);
        Assert.False(Directory.Exists(folder.PlannedPath));

        var path = await folder.WriteAsync(7, ExecutionId, Encoding.UTF8.GetBytes("{}"), Token);
        Assert.Equal(Path.Combine(store.Root, "2026-12-02", "18-30-15_Agent_10", $"007_{ExecutionId:D}.json"), path);
        Assert.Equal(Path.GetDirectoryName(path), folder.CreatedPath);
        await Assert.ThrowsAsync<ExportFileException>(() => folder.WriteAsync(7, ExecutionId, Encoding.UTF8.GetBytes("{}"), Token));
    }

    [Fact]
    public void IndexWidth_GrowsForLargeBatches()
    {
        Assert.Equal(3, BatchFolder.IndexWidth(20));
        Assert.Equal(3, BatchFolder.IndexWidth(999));
        Assert.Equal(4, BatchFolder.IndexWidth(1500));
    }
}
