using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowiseTrace.Core;

namespace FlowiseTrace.Tests;

/// <summary>Programmable HTTP handler: records every request and measures concurrency. No network access.</summary>
internal sealed class FakeHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;
    private int _inFlight;
    private int _maxInFlight;

    public FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) => _responder = responder;

    public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : this((request, _) => Task.FromResult(responder(request)))
    {
    }

    public ConcurrentQueue<RecordedRequest> Requests { get; } = new();

    public int MaxInFlight => Volatile.Read(ref _maxInFlight);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(new RecordedRequest(
            request.Method,
            request.RequestUri!,
            request.Headers.Authorization?.ToString(),
            request.Headers.TryGetValues("x-api-key", out var keys) ? keys.Single() : null,
            request.Headers.Accept.ToString()));
        var now = Interlocked.Increment(ref _inFlight);
        int max;
        while (now > (max = Volatile.Read(ref _maxInFlight)) && Interlocked.CompareExchange(ref _maxInFlight, now, max) != max)
        {
        }

        try
        {
            return await _responder(request, cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }
}

internal sealed record RecordedRequest(HttpMethod Method, Uri Uri, string? Authorization, string? ApiKey, string Accept);

internal static class Http
{
    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Json(JsonNode node, HttpStatusCode status = HttpStatusCode.OK) => Json(node.ToJsonString(), status);

    public static HttpResponseMessage Status(HttpStatusCode status, string body = "") =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

/// <summary>Synthetic executions in the shape returned by GET /api/v1/executions/{id} (executionData as a JSON string).</summary>
internal static class Synthetic
{
    public static readonly Uri BaseUri = new("https://flowise.test.example/");
    public const string Credential = "test-key-0123456789abcdef";

    public static FlowiseConnection Connection(Uri? baseUri = null) => new(baseUri ?? BaseUri, Credential);

    public static Guid IdFor(int n) => new($"00000000-0000-4000-8000-{n:D12}");

    public static JsonArray Nodes(int count = 3)
    {
        var nodes = new JsonArray();
        for (var i = 0; i < count; i++)
        {
            nodes.Add(new JsonObject
            {
                ["nodeId"] = i == 0 ? "startAgentflow_0" : "agentAgentflow_0",
                ["nodeLabel"] = i == 0 ? "Start" : "Agent",
                ["data"] = new JsonObject
                {
                    ["input"] = new JsonObject { ["question"] = $"Question {i}" },
                    ["output"] = new JsonObject { ["content"] = $"Answer {i}", ["calledTools"] = new JsonArray() },
                },
                ["previousNodeIds"] = new JsonArray(),
                ["status"] = "FINISHED",
            });
        }

        return nodes;
    }

    public static JsonObject Execution(Guid id, Guid agentflowId, string state = "FINISHED", JsonNode? executionData = null, string createdDate = "2026-10-05T18:17:29.182Z")
    {
        return new JsonObject
        {
            ["id"] = id.ToString("D"),
            ["executionData"] = executionData ?? JsonValue.Create(Nodes().ToJsonString()),
            ["state"] = state,
            ["agentflowId"] = agentflowId.ToString("D"),
            ["sessionId"] = "99999999-8888-4777-8666-555555555555",
            ["action"] = null,
            ["isPublic"] = null,
            ["createdDate"] = createdDate,
            ["updatedDate"] = "2026-10-05T18:17:34.184Z",
            ["stoppedDate"] = null,
            ["workspaceId"] = "12345678-1234-4234-8234-123456789abc",
        };
    }

    /// <summary>List item as returned by the listing endpoint: execution plus the joined agentflow entity.</summary>
    public static JsonObject ListItem(Guid id, Guid agentflowId, string agentflowName = "Support Agent")
    {
        var item = Execution(id, agentflowId);
        item["agentflow"] = new JsonObject { ["id"] = agentflowId.ToString("D"), ["name"] = agentflowName, ["flowData"] = "{\"nodes\":[]}" };
        return item;
    }

    public static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    public static string ReadFixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name), Encoding.UTF8);

    public static bool JsonEquals(JsonNode? a, JsonNode? b) => JsonNode.DeepEquals(a, b);

    public static JsonNode ReadJsonFile(string path) =>
        JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8), documentOptions: new JsonDocumentOptions { MaxDepth = 1000 })!;
}

/// <summary>
/// In-memory Flowise for batch tests: serves the listing (updatedDate DESC order = list order) and details.
/// </summary>
internal sealed class FakeFlowise
{
    private readonly object _gate = new();

    public FakeFlowise(Guid agentflowId, int count, string agentflowName = "Support Agent")
    {
        AgentflowId = agentflowId;
        AgentflowName = agentflowName;
        for (var i = 1; i <= count; i++)
        {
            Executions.Add(Synthetic.IdFor(i));
        }
    }

    public Guid AgentflowId { get; }

    public string AgentflowName { get; }

    public List<Guid> Executions { get; } = [];

    public Func<int, int, int, (IReadOnlyList<Guid> Ids, int Total)>? ListOverride { get; set; }

    public Func<Guid, CancellationToken, Task<HttpResponseMessage?>>? DetailOverride { get; set; }

    public Func<Guid, Guid>? AgentflowOfDetail { get; set; }

    public bool OmitTotal { get; set; }

    public int ListCalls;

    public int DetailCalls;

    public TimeSpan DetailDelay { get; set; } = TimeSpan.Zero;

    public FakeHandler CreateHandler() => new(async (request, token) =>
    {
        var uri = request.RequestUri!;
        if (uri.AbsolutePath.EndsWith("/api/v1/executions", StringComparison.Ordinal))
        {
            Interlocked.Increment(ref ListCalls);
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            Assert.Equal(AgentflowId.ToString("D"), query["agentflowId"]);
            var page = int.Parse(query["page"]!);
            var limit = int.Parse(query["limit"]!);
            IReadOnlyList<Guid> ids;
            int total;
            if (ListOverride is not null)
            {
                (ids, total) = ListOverride(page, limit, ListCalls);
            }
            else
            {
                lock (_gate)
                {
                    ids = Executions.Skip((page - 1) * limit).Take(limit).ToList();
                    total = Executions.Count;
                }
            }

            var data = new JsonArray(ids.Select(id => (JsonNode)Synthetic.ListItem(id, AgentflowId, AgentflowName)).ToArray());
            var body = new JsonObject { ["data"] = data };
            if (!OmitTotal)
            {
                body["total"] = total;
            }

            return Http.Json(body);
        }

        var idText = uri.Segments[^1];
        var id = Guid.Parse(idText);
        Interlocked.Increment(ref DetailCalls);
        if (DetailDelay > TimeSpan.Zero)
        {
            await Task.Delay(DetailDelay, token);
        }

        if (DetailOverride is not null && await DetailOverride(id, token) is { } custom)
        {
            return custom;
        }

        var agentflow = AgentflowOfDetail?.Invoke(id) ?? AgentflowId;
        return Http.Json(Synthetic.Execution(id, agentflow));
    });
}

internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "FlowiseTraceTests", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public string[] AllFiles() => Directory.GetFiles(Path, "*", SearchOption.AllDirectories);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal static class NoDelay
{
    public static readonly List<TimeSpan> Recorded = [];

    public static RetryPolicy Policy(List<TimeSpan>? record = null) => new((delay, token) =>
    {
        lock (record ?? Recorded)
        {
            (record ?? Recorded).Add(delay);
        }

        token.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    });
}
