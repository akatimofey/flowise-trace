using System.Net;
using System.Text.Json.Nodes;
using FlowiseTrace.Core;

namespace FlowiseTrace.Tests;

public sealed class BatchExporterTests : IDisposable
{
    private static readonly Guid Agentflow = Guid.Parse("ba464497-28a5-4250-b32c-e9eaf2e77d4d");
    private static readonly DateTimeOffset Started = new(2026, 12, 2, 18, 45, 20, TimeSpan.Zero);
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private (BatchExecutionExporter Exporter, FakeHandler Handler) Create(FakeFlowise flowise, RetryPolicy? retry = null)
    {
        var handler = flowise.CreateHandler();
        var client = new FlowiseClient(handler, Synthetic.Connection());
        var store = new ExecutionFileStore(_temp.Combine("executions"), TimeZoneInfo.Utc);
        return (new BatchExecutionExporter(client, store, retry ?? NoDelay.Policy([]), () => Started), handler);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string[] JsonFiles(string folder) =>
        Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

    [Theory]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(37)]
    public async Task ExportsRequestedCount_OneFilePerExecution_InListOrder(int count)
    {
        var flowise = new FakeFlowise(Agentflow, 200);
        var (exporter, _) = Create(flowise);

        var result = await exporter.ExportAsync(Agentflow, count, null, Token);

        Assert.Equal(count, result.Saved);
        Assert.Equal(0, result.Failed);
        Assert.False(result.Cancelled);
        Assert.Null(result.SystemError);
        Assert.Equal(_temp.Combine("executions", "2026-12-02", $"18-45-20_Support-Agent_{count}"), result.FolderPath);
        var files = JsonFiles(result.FolderPath!);
        Assert.Equal(count, files.Length);
        for (var i = 0; i < count; i++)
        {
            Assert.Equal($"{i + 1:D3}_{Synthetic.IdFor(i + 1):D}.json", files[i]);
        }

        // Each file is a full normalized execution detail (not the listing entry).
        var first = Synthetic.ReadJsonFile(Path.Combine(result.FolderPath!, files[0]));
        Assert.IsType<JsonArray>(first["executionData"]);
        Assert.Null(first["agentflow"]);
    }

    [Fact]
    public async Task LargeCount_PaginatesWithPagesOfFifty()
    {
        var flowise = new FakeFlowise(Agentflow, 400);
        var (exporter, handler) = Create(flowise);

        var result = await exporter.ExportAsync(Agentflow, 150, null, Token);

        Assert.Equal(150, result.Saved);
        Assert.Equal(3, flowise.ListCalls);
        var listUris = handler.Requests.Where(r => r.Uri.AbsolutePath.EndsWith("/executions", StringComparison.Ordinal)).Select(r => r.Uri.Query).ToArray();
        Assert.All(listUris, q => Assert.Contains("limit=50", q));
        Assert.Contains(listUris, q => q.Contains("page=3"));
        Assert.All(handler.Requests, r => Assert.StartsWith("https://flowise.test.example/api/v1/executions", r.Uri.ToString()));
        Assert.Equal(150, flowise.DetailCalls);
    }

    [Fact]
    public async Task NoRequestIsEverUnfiltered()
    {
        var flowise = new FakeFlowise(Agentflow, 30);
        var (exporter, handler) = Create(flowise);
        await exporter.ExportAsync(Agentflow, 20, null, Token);
        foreach (var request in handler.Requests.Where(r => r.Uri.AbsolutePath.EndsWith("/executions", StringComparison.Ordinal)))
        {
            Assert.Contains($"agentflowId={Agentflow:D}", request.Uri.Query);
        }
    }

    [Fact]
    public async Task FewerAvailable_ExportsWhatExists()
    {
        var flowise = new FakeFlowise(Agentflow, 12);
        var (exporter, _) = Create(flowise);

        var result = await exporter.ExportAsync(Agentflow, 20, null, Token);

        Assert.Equal(12, result.Selected);
        Assert.Equal(12, result.Saved);
        Assert.Equal(20, result.Requested);
        Assert.False(result.ListingIncomplete);
        Assert.EndsWith("_20", result.FolderPath);
        Assert.Equal(1, flowise.ListCalls);
    }

    [Fact]
    public async Task EmptyHistory_CreatesNoFolder()
    {
        var flowise = new FakeFlowise(Agentflow, 0);
        var (exporter, _) = Create(flowise);

        var result = await exporter.ExportAsync(Agentflow, 10, null, Token);

        Assert.Equal(0, result.Selected);
        Assert.Null(result.FolderPath);
        Assert.Empty(Directory.GetDirectories(_temp.Combine("executions")));
        Assert.Equal(0, flowise.DetailCalls);
    }

    [Fact]
    public async Task DuplicateIdsAcrossPages_AreSkippedAndOrderIsKept()
    {
        // Records shift between page requests (new activity on top): page 2 repeats the last two IDs of page 1.
        var flowise = new FakeFlowise(Agentflow, 0)
        {
            ListOverride = (page, limit, _) =>
            {
                var start = page == 1 ? 1 : ((page - 1) * limit) - 1;
                return ([.. Enumerable.Range(start, limit).Select(Synthetic.IdFor)], 200);
            },
        };
        var (exporter, _) = Create(flowise);

        var result = await exporter.ExportAsync(Agentflow, 60, null, Token);

        Assert.Equal(60, result.Selected);
        Assert.Equal(60, result.Saved);
        var files = JsonFiles(result.FolderPath!);
        Assert.Equal(60, files.Select(f => f[4..]).Distinct().Count());
        for (var i = 0; i < 60; i++)
        {
            Assert.Equal($"{i + 1:D3}_{Synthetic.IdFor(i + 1):D}.json", files[i]);
        }

        Assert.Equal(2, flowise.ListCalls);
    }

    [Fact]
    public async Task RepeatedPage_StopsPaginationLoop()
    {
        var flowise = new FakeFlowise(Agentflow, 0)
        {
            // Server ignores "page": always the same 50 executions while claiming 500 exist.
            ListOverride = (_, _, _) => ([.. Enumerable.Range(1, 50).Select(Synthetic.IdFor)], 500),
        };
        var (exporter, _) = Create(flowise);

        var result = await exporter.ExportAsync(Agentflow, 120, null, Token);

        Assert.Equal(2, flowise.ListCalls);
        Assert.Equal(50, result.Saved);
        Assert.True(result.ListingIncomplete);
        Assert.Equal(500, result.AvailableTotal);
    }

    [Fact]
    public async Task PagesWithoutNewIds_StopWithinRequestBudget()
    {
        var calls = 0;
        var flowise = new FakeFlowise(Agentflow, 0)
        {
            // Alternating pages of already-seen IDs: never identical to the previous page, never new.
            ListOverride = (page, _, _) =>
            {
                calls++;
                return page == 1
                    ? ([.. Enumerable.Range(1, 50).Select(Synthetic.IdFor)], 1000)
                    : ([.. Enumerable.Range(1, 50).Select(i => Synthetic.IdFor(page % 2 == 0 ? 51 - i : i))], 1000);
            },
        };
        var (exporter, _) = Create(flowise);

        var result = await exporter.ExportAsync(Agentflow, 200, null, Token);

        Assert.True(calls <= (200 / 50) + BatchExecutionExporter.ExtraPageBudget);
        Assert.Equal(50, result.Saved);
        Assert.True(result.ListingIncomplete);
    }

    [Fact]
    public async Task ListingWithoutTotal_StopsOnShortPage()
    {
        var flowise = new FakeFlowise(Agentflow, 60) { OmitTotal = true };
        var (exporter, _) = Create(flowise);
        var result = await exporter.ExportAsync(Agentflow, 100, null, Token);
        Assert.Equal(60, result.Saved);
        Assert.Equal(2, flowise.ListCalls);
        Assert.False(result.ListingIncomplete);
    }

    [Fact]
    public async Task CrossAgentflowListing_StopsBeforeAnyDownload()
    {
        var other = Guid.NewGuid();
        var handler = new FakeHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/executions", StringComparison.Ordinal)
                ? Http.Json(new JsonObject
                {
                    ["data"] = new JsonArray(Synthetic.ListItem(Synthetic.IdFor(1), Agentflow), Synthetic.ListItem(Synthetic.IdFor(2), other)),
                    ["total"] = 2,
                })
                : Http.Json(Synthetic.Execution(Synthetic.IdFor(1), Agentflow)));
        var exporter = new BatchExecutionExporter(new FlowiseClient(handler, Synthetic.Connection()),
            new ExecutionFileStore(_temp.Combine("executions"), TimeZoneInfo.Utc), NoDelay.Policy([]), () => Started);

        var result = await exporter.ExportAsync(Agentflow, 10, null, Token);

        Assert.Equal(FlowiseErrorKind.CrossAgentflow, result.SystemErrorKind);
        Assert.Equal(0, result.Saved);
        Assert.Null(result.FolderPath);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task CrossAgentflowDetail_IsNotSaved()
    {
        var flowise = new FakeFlowise(Agentflow, 5)
        {
            AgentflowOfDetail = id => id == Synthetic.IdFor(3) ? Guid.NewGuid() : Agentflow,
        };
        var (exporter, _) = Create(flowise);

        var result = await exporter.ExportAsync(Agentflow, 5, null, Token);

        Assert.Equal(4, result.Saved);
        Assert.Equal(1, result.Failed);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(3, failure.Index);
        Assert.Contains("different Agentflow", failure.Message);
        Assert.DoesNotContain(JsonFiles(result.FolderPath!), f => f.StartsWith("003_", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DetailWithDifferentId_IsNotSaved()
    {
        var flowise = new FakeFlowise(Agentflow, 3)
        {
            DetailOverride = (id, _) => Task.FromResult<HttpResponseMessage?>(id == Synthetic.IdFor(2)
                ? Http.Json(Synthetic.Execution(Synthetic.IdFor(99), Agentflow))
                : null),
        };
        var (exporter, _) = Create(flowise);
        var result = await exporter.ExportAsync(Agentflow, 3, null, Token);
        Assert.Equal(2, result.Saved);
        Assert.Contains("different execution", Assert.Single(result.Failures).Message);
    }

    [Fact]
    public async Task Concurrency_IsAtMostThree()
    {
        var flowise = new FakeFlowise(Agentflow, 30) { DetailDelay = TimeSpan.FromMilliseconds(40) };
        var (exporter, handler) = Create(flowise);

        var result = await exporter.ExportAsync(Agentflow, 30, null, Token);

        Assert.Equal(30, result.Saved);
        Assert.True(handler.MaxInFlight <= BatchExecutionExporter.MaxConcurrency, $"max in flight {handler.MaxInFlight}");
        Assert.True(handler.MaxInFlight >= 2, "downloads should run in parallel");
    }

    [Fact]
    public async Task Transient429_IsRetriedThenSucceeds()
    {
        var attempts = new Dictionary<Guid, int>();
        var delays = new List<TimeSpan>();
        var flowise = new FakeFlowise(Agentflow, 4)
        {
            DetailOverride = (id, _) =>
            {
                lock (attempts)
                {
                    attempts[id] = attempts.GetValueOrDefault(id) + 1;
                    if (id == Synthetic.IdFor(2) && attempts[id] <= 2)
                    {
                        var response = Http.Status(HttpStatusCode.TooManyRequests);
                        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(2));
                        return Task.FromResult<HttpResponseMessage?>(response);
                    }
                }

                return Task.FromResult<HttpResponseMessage?>(null);
            },
        };
        var (exporter, _) = Create(flowise, NoDelay.Policy(delays));

        var result = await exporter.ExportAsync(Agentflow, 4, null, Token);

        Assert.Equal(4, result.Saved);
        Assert.Equal(3, attempts[Synthetic.IdFor(2)]);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2)], delays);
    }

    [Fact]
    public async Task PersistentServerError_IsBoundedAndCountedAsFailure()
    {
        var attempts = 0;
        var flowise = new FakeFlowise(Agentflow, 5)
        {
            DetailOverride = (id, _) =>
            {
                if (id == Synthetic.IdFor(4))
                {
                    Interlocked.Increment(ref attempts);
                    return Task.FromResult<HttpResponseMessage?>(Http.Status(HttpStatusCode.BadGateway));
                }

                return Task.FromResult<HttpResponseMessage?>(null);
            },
        };
        var (exporter, _) = Create(flowise);

        var result = await exporter.ExportAsync(Agentflow, 5, null, Token);

        Assert.Equal(1 + RetryPolicy.MaxRetries, attempts);
        Assert.Equal(4, result.Saved);
        Assert.Equal(1, result.Failed);
        Assert.Null(result.SystemError);
    }

    [Fact]
    public async Task MissingExecution_IsPartialFailure()
    {
        var flowise = new FakeFlowise(Agentflow, 6)
        {
            DetailOverride = (id, _) => Task.FromResult<HttpResponseMessage?>(id == Synthetic.IdFor(1)
                ? Http.Status(HttpStatusCode.InternalServerError, "{\"message\":\"Execution x not found\"}")
                : null),
        };
        var (exporter, _) = Create(flowise);
        var result = await exporter.ExportAsync(Agentflow, 6, null, Token);
        Assert.Equal(5, result.Saved);
        Assert.Equal("Execution not found.", Assert.Single(result.Failures).Message);
        Assert.Equal(6, flowise.DetailCalls); // not-found is not retried
    }

    [Fact]
    public async Task AuthorizationFailure_StopsBatch()
    {
        var flowise = new FakeFlowise(Agentflow, 40)
        {
            DetailDelay = TimeSpan.FromMilliseconds(10),
            DetailOverride = (id, _) => Task.FromResult<HttpResponseMessage?>(id == Synthetic.IdFor(5) ? Http.Status(HttpStatusCode.Forbidden) : null),
        };
        var (exporter, _) = Create(flowise);

        var result = await exporter.ExportAsync(Agentflow, 40, null, Token);

        Assert.Equal(FlowiseErrorKind.Forbidden, result.SystemErrorKind);
        Assert.False(result.Cancelled);
        Assert.True(result.Saved < 40);
        Assert.True(flowise.DetailCalls < 40, "no new requests after a systemic failure");
        if (result.FolderPath is not null)
        {
            Assert.Equal(result.Saved, JsonFiles(result.FolderPath).Length);
        }
    }

    [Fact]
    public async Task ListingUnauthorized_IsSystemErrorWithoutFolder()
    {
        var handler = new FakeHandler(_ => Http.Status(HttpStatusCode.Unauthorized));
        var exporter = new BatchExecutionExporter(new FlowiseClient(handler, Synthetic.Connection()),
            new ExecutionFileStore(_temp.Combine("executions"), TimeZoneInfo.Utc), NoDelay.Policy([]), () => Started);
        var result = await exporter.ExportAsync(Agentflow, 10, null, Token);
        Assert.Equal(FlowiseErrorKind.Unauthorized, result.SystemErrorKind);
        Assert.Null(result.FolderPath);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task CancelDuringPagination_SavesNothing()
    {
        using var cts = new CancellationTokenSource();
        var flowise = new FakeFlowise(Agentflow, 0)
        {
            ListOverride = (page, _, _) =>
            {
                if (page == 2)
                {
                    cts.Cancel();
                }

                return ([.. Enumerable.Range((page - 1) * 50 + 1, 50).Select(Synthetic.IdFor)], 500);
            },
        };
        var (exporter, _) = Create(flowise);

        var result = await exporter.ExportAsync(Agentflow, 150, null, cts.Token);

        Assert.True(result.Cancelled);
        Assert.Equal(0, result.Saved);
        Assert.Null(result.FolderPath);
        Assert.Equal(0, flowise.DetailCalls);
    }

    [Fact]
    public async Task CancelDuringDownload_KeepsSavedFilesAndLeavesNoTempFiles()
    {
        using var cts = new CancellationTokenSource();
        var saved = 0;
        var flowise = new FakeFlowise(Agentflow, 30) { DetailDelay = TimeSpan.FromMilliseconds(30) };
        var (exporter, _) = Create(flowise);
        var progress = new SyncProgress(p =>
        {
            if (p.Phase == BatchPhase.Downloading && p.Saved >= 5 && Interlocked.Exchange(ref saved, 1) == 0)
            {
                cts.Cancel();
            }
        });

        var result = await exporter.ExportAsync(Agentflow, 30, progress, cts.Token);

        Assert.True(result.Cancelled);
        Assert.InRange(result.Saved, 5, 29);
        Assert.Equal(0, result.Failed);
        Assert.Equal(result.Saved, JsonFiles(result.FolderPath!).Length);
        Assert.DoesNotContain(_temp.AllFiles(), f => f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
        Assert.True(flowise.DetailCalls < 30);
    }

    [Fact]
    public async Task Progress_ReportsListingThenMonotonicDownloadCounts()
    {
        var reports = new List<BatchProgress>();
        var flowise = new FakeFlowise(Agentflow, 8);
        var (exporter, _) = Create(flowise);
        await exporter.ExportAsync(Agentflow, 8, new SyncProgress(reports.Add), Token);

        Assert.Equal(BatchPhase.Listing, reports[0].Phase);
        var downloads = reports.Where(r => r.Phase == BatchPhase.Downloading).ToList();
        Assert.Equal(Enumerable.Range(0, 9), downloads.Select(r => r.Completed));
        Assert.All(downloads, r => Assert.Equal(8, r.Total));
        Assert.Equal(8, downloads[^1].Saved);
    }

    [Fact]
    public async Task RepeatedBatches_GetUniqueFolders()
    {
        var flowise = new FakeFlowise(Agentflow, 3);
        var (exporter, _) = Create(flowise);
        var a = await exporter.ExportAsync(Agentflow, 3, null, Token);
        var b = await exporter.ExportAsync(Agentflow, 3, null, Token);
        Assert.NotEqual(a.FolderPath, b.FolderPath);
        Assert.EndsWith("_3-2", b.FolderPath);
        Assert.Equal(3, JsonFiles(a.FolderPath!).Length);
        Assert.Equal(3, JsonFiles(b.FolderPath!).Length);
    }

    [Fact]
    public async Task AgentflowNameMissing_UsesAgentflowId()
    {
        var flowise = new FakeFlowise(Agentflow, 2, agentflowName: "");
        var (exporter, _) = Create(flowise);
        var result = await exporter.ExportAsync(Agentflow, 2, null, Token);
        Assert.EndsWith($"18-45-20_{Agentflow:D}_2", result.FolderPath);
    }

    [Fact]
    public async Task UnsafeAgentflowName_IsSanitized()
    {
        var flowise = new FakeFlowise(Agentflow, 1, agentflowName: @"..\..\Windows\System32 <CON>: ""Агент"" ?*|");
        var (exporter, _) = Create(flowise);
        var result = await exporter.ExportAsync(Agentflow, 1, null, Token);
        var name = Path.GetFileName(result.FolderPath!);
        Assert.Equal("18-45-20_Windows-System32-CON-Агент_1", name);
        Assert.StartsWith(_temp.Combine("executions"), result.FolderPath);
    }

    private sealed class SyncProgress(Action<BatchProgress> onReport) : IProgress<BatchProgress>
    {
        public void Report(BatchProgress value) => onReport(value);
    }
}
