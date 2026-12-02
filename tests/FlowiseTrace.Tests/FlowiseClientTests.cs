using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json.Nodes;
using FlowiseTrace.Core;

namespace FlowiseTrace.Tests;

public sealed class FlowiseClientTests
{
    private static readonly Guid ExecutionId = Guid.Parse("11111111-2222-4333-8444-555555555555");
    private static readonly Guid Agentflow = Guid.Parse("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee");

    private static FlowiseClient Client(FakeHandler handler, TimeSpan? timeout = null, Uri? baseUri = null) =>
        new(handler, Synthetic.Connection(baseUri), timeout);

    [Fact]
    public async Task GetExecution_UsesV4EndpointAndHeaders()
    {
        var handler = new FakeHandler(_ => Http.Json(Synthetic.Execution(ExecutionId, Agentflow)));
        FlowiseUrls.TryNormalizeBaseUrl("https://example.com/flowise/", out var baseUri, out _);
        var result = await Client(handler, baseUri: baseUri).GetExecutionAsync(ExecutionId, TestContext.Current.CancellationToken);

        Assert.Equal(ExecutionId.ToString("D"), result["id"]!.GetValue<string>());
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"https://example.com/flowise/api/v1/executions/{ExecutionId:D}", request.Uri.ToString());
        Assert.Equal("Bearer " + Synthetic.Credential, request.Authorization);
        Assert.Equal(Synthetic.Credential, request.ApiKey);
        Assert.Equal("application/json", request.Accept);
    }

    [Fact]
    public async Task ListExecutions_FiltersByAgentflowAndParsesPage()
    {
        var body = new JsonObject
        {
            ["data"] = new JsonArray(Synthetic.ListItem(ExecutionId, Agentflow, "My Agent")),
            ["total"] = 7,
        };
        var handler = new FakeHandler(_ => Http.Json(body));
        var page = await Client(handler).ListExecutionsAsync(Agentflow, 2, 50, TestContext.Current.CancellationToken);

        Assert.Equal(7, page.Total);
        var item = Assert.Single(page.Items);
        Assert.Equal(ExecutionId, item.Id);
        Assert.Equal("My Agent", item.AgentflowName);
        Assert.Equal($"https://flowise.test.example/api/v1/executions?agentflowId={Agentflow:D}&page=2&limit=50",
            Assert.Single(handler.Requests).Uri.ToString());
    }

    [Theory]
    [InlineData("{\"total\":1}")]
    [InlineData("{\"data\":{},\"total\":1}")]
    [InlineData("{\"data\":[],\"total\":\"many\"}")]
    [InlineData("{\"data\":[{\"id\":\"not-a-uuid\"}],\"total\":1}")]
    [InlineData("{\"data\":[42],\"total\":1}")]
    [InlineData("[]")]
    public async Task ListExecutions_RejectsUnexpectedShapes(string json)
    {
        var handler = new FakeHandler(_ => Http.Json(json));
        var ex = await Assert.ThrowsAsync<FlowiseApiException>(() =>
            Client(handler).ListExecutionsAsync(Agentflow, 1, 10, TestContext.Current.CancellationToken));
        Assert.Equal(FlowiseErrorKind.UnexpectedResponse, ex.Kind);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, FlowiseErrorKind.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden, FlowiseErrorKind.Forbidden)]
    [InlineData(HttpStatusCode.NotFound, FlowiseErrorKind.NotFound)]
    [InlineData(HttpStatusCode.TooManyRequests, FlowiseErrorKind.RateLimited)]
    [InlineData(HttpStatusCode.InternalServerError, FlowiseErrorKind.ServerError)]
    [InlineData(HttpStatusCode.BadGateway, FlowiseErrorKind.ServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable, FlowiseErrorKind.ServerError)]
    [InlineData(HttpStatusCode.GatewayTimeout, FlowiseErrorKind.ServerError)]
    [InlineData(HttpStatusCode.BadRequest, FlowiseErrorKind.HttpError)]
    [InlineData(HttpStatusCode.Found, FlowiseErrorKind.Redirect)]
    [InlineData(HttpStatusCode.MovedPermanently, FlowiseErrorKind.Redirect)]
    [InlineData(HttpStatusCode.TemporaryRedirect, FlowiseErrorKind.Redirect)]
    public async Task HttpStatus_IsClassified(HttpStatusCode status, FlowiseErrorKind expected)
    {
        var handler = new FakeHandler(_ =>
        {
            var response = Http.Status(status, "{\"message\":\"secret server detail\"}");
            if ((int)status is >= 300 and < 400)
            {
                response.Headers.Location = new Uri("https://login.other-host.example/sso");
            }

            return response;
        });
        var ex = await Assert.ThrowsAsync<FlowiseApiException>(() =>
            Client(handler).GetExecutionAsync(ExecutionId, TestContext.Current.CancellationToken));

        Assert.Equal(expected, ex.Kind);
        Assert.Equal((int)status, ex.StatusCode);
        Assert.DoesNotContain("secret server detail", ex.Message);
        Assert.Single(handler.Requests); // redirects are never followed
    }

    [Fact]
    public async Task ListingNotFound_MeansApiNotFound()
    {
        var handler = new FakeHandler(_ => Http.Status(HttpStatusCode.NotFound));
        var ex = await Assert.ThrowsAsync<FlowiseApiException>(() =>
            Client(handler).ListExecutionsAsync(Agentflow, 1, 1, TestContext.Current.CancellationToken));
        Assert.Equal(FlowiseErrorKind.ApiNotFound, ex.Kind);
        Assert.True(ex.IsSystemic);
    }

    [Fact]
    public async Task UpstreamNotFoundWrappedIn500_IsMissingExecution()
    {
        var handler = new FakeHandler(_ => Http.Status(HttpStatusCode.InternalServerError,
            $"{{\"statusCode\":500,\"success\":false,\"message\":\"Error: executionsService.getExecutionById - Execution {ExecutionId} not found\"}}"));
        var ex = await Assert.ThrowsAsync<FlowiseApiException>(() =>
            Client(handler).GetExecutionAsync(ExecutionId, TestContext.Current.CancellationToken));
        Assert.Equal(FlowiseErrorKind.NotFound, ex.Kind);
        Assert.False(ex.IsTransient);
    }

    [Fact]
    public async Task RetryAfter_IsRead()
    {
        var handler = new FakeHandler(_ =>
        {
            var response = Http.Status(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return response;
        });
        var ex = await Assert.ThrowsAsync<FlowiseApiException>(() =>
            Client(handler).GetExecutionAsync(ExecutionId, TestContext.Current.CancellationToken));
        Assert.Equal(TimeSpan.FromSeconds(7), ex.RetryAfter);
    }

    [Fact]
    public async Task MalformedJson_IsReported()
    {
        var handler = new FakeHandler(_ => Http.Json("{\"id\": \"x\", "));
        var ex = await Assert.ThrowsAsync<FlowiseApiException>(() =>
            Client(handler).GetExecutionAsync(ExecutionId, TestContext.Current.CancellationToken));
        Assert.Equal(FlowiseErrorKind.MalformedJson, ex.Kind);
    }

    [Fact]
    public async Task HtmlPage_IsNotTreatedAsData()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html><body>Sign in</body></html>", System.Text.Encoding.UTF8, "text/html"),
        });
        var ex = await Assert.ThrowsAsync<FlowiseApiException>(() =>
            Client(handler).GetExecutionAsync(ExecutionId, TestContext.Current.CancellationToken));
        Assert.Equal(FlowiseErrorKind.NotJson, ex.Kind);
    }

    [Fact]
    public async Task NonObjectResponse_IsUnexpected()
    {
        var handler = new FakeHandler(_ => Http.Json("[1,2,3]"));
        var ex = await Assert.ThrowsAsync<FlowiseApiException>(() =>
            Client(handler).GetExecutionAsync(ExecutionId, TestContext.Current.CancellationToken));
        Assert.Equal(FlowiseErrorKind.UnexpectedResponse, ex.Kind);
    }

    [Fact]
    public async Task Timeout_IsReportedAsTimeoutNotCancellation()
    {
        var handler = new FakeHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return Http.Status(HttpStatusCode.OK);
        });
        var ex = await Assert.ThrowsAsync<FlowiseApiException>(() =>
            Client(handler, TimeSpan.FromMilliseconds(100)).GetExecutionAsync(ExecutionId, TestContext.Current.CancellationToken));
        Assert.Equal(FlowiseErrorKind.Timeout, ex.Kind);
    }

    [Fact]
    public async Task UserCancellation_ThrowsOperationCanceled()
    {
        using var cts = new CancellationTokenSource();
        var handler = new FakeHandler(async (_, token) =>
        {
            await cts.CancelAsync();
            await Task.Delay(Timeout.Infinite, token);
            return Http.Status(HttpStatusCode.OK);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(handler).GetExecutionAsync(ExecutionId, cts.Token));
    }

    public static TheoryData<Exception, FlowiseErrorKind> TransportFailures() => new()
    {
        { new HttpRequestException(HttpRequestError.NameResolutionError, "No such host", new SocketException(11001)), FlowiseErrorKind.NameResolution },
        { new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused", new SocketException(10061)), FlowiseErrorKind.Connectivity },
        { new HttpRequestException(HttpRequestError.SecureConnectionError, "SSL failed", new AuthenticationException("cert")), FlowiseErrorKind.Tls },
        { new HttpRequestException(HttpRequestError.ResponseEnded, "ended"), FlowiseErrorKind.Connectivity },
        { new IOException("reset"), FlowiseErrorKind.Connectivity },
    };

    [Theory]
    [MemberData(nameof(TransportFailures))]
    public async Task TransportFailures_AreClassified(Exception failure, FlowiseErrorKind expected)
    {
        var handler = new FakeHandler((_, _) => Task.FromException<HttpResponseMessage>(failure));
        var ex = await Assert.ThrowsAsync<FlowiseApiException>(() =>
            Client(handler).GetExecutionAsync(ExecutionId, TestContext.Current.CancellationToken));
        Assert.Equal(expected, ex.Kind);
    }

    [Fact]
    public async Task CredentialNeverAppearsInErrors()
    {
        var statuses = new[] { 301, 400, 401, 403, 404, 429, 500, 503 };
        foreach (var status in statuses)
        {
            var handler = new FakeHandler(_ => Http.Status((HttpStatusCode)status, $"{{\"echo\":\"{Synthetic.Credential}\"}}"));
            var ex = await Assert.ThrowsAsync<FlowiseApiException>(() =>
                Client(handler).GetExecutionAsync(ExecutionId, TestContext.Current.CancellationToken));
            Assert.DoesNotContain(Synthetic.Credential, ex.ToString());
        }

        Assert.DoesNotContain(Synthetic.Credential, Synthetic.Connection().ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("line\r\nInjected: 1")]
    [InlineData("ключ")]
    public void Connection_RejectsUnsafeCredentials(string credential) =>
        Assert.Throws<ArgumentException>(() => new FlowiseConnection(Synthetic.BaseUri, credential));

    [Fact]
    public void DefaultHandler_DoesNotFollowRedirectsOrStoreCookies()
    {
        using var handler = FlowiseClient.CreateDefaultHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.Null(handler.SslOptions.RemoteCertificateValidationCallback);
        Assert.Equal(TimeSpan.FromSeconds(90), FlowiseClient.DefaultTimeout);
    }
}

public sealed class RetryPolicyTests
{
    [Fact]
    public async Task TransientFailures_AreRetriedAtMostTwice()
    {
        var calls = 0;
        var delays = new List<TimeSpan>();
        var ex = await Assert.ThrowsAsync<FlowiseApiException>(() => NoDelay.Policy(delays).ExecuteAsync<int>(_ =>
        {
            calls++;
            throw new FlowiseApiException(FlowiseErrorKind.ServerError, "x", 503);
        }, TestContext.Current.CancellationToken));
        Assert.Equal(3, calls);
        Assert.Equal(2, delays.Count);
        Assert.Equal(503, ex.StatusCode);
    }

    [Theory]
    [InlineData(FlowiseErrorKind.Unauthorized, 401)]
    [InlineData(FlowiseErrorKind.Forbidden, 403)]
    [InlineData(FlowiseErrorKind.NotFound, 404)]
    [InlineData(FlowiseErrorKind.ServerError, 500)]
    [InlineData(FlowiseErrorKind.MalformedJson, 200)]
    [InlineData(FlowiseErrorKind.Timeout, null)]
    [InlineData(FlowiseErrorKind.Tls, null)]
    public async Task NonTransientFailures_AreNotRetried(FlowiseErrorKind kind, int? status)
    {
        var calls = 0;
        await Assert.ThrowsAsync<FlowiseApiException>(() => NoDelay.Policy([]).ExecuteAsync<int>(_ =>
        {
            calls++;
            throw new FlowiseApiException(kind, "x", status);
        }, TestContext.Current.CancellationToken));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task RateLimit_HonorsRetryAfterWithinCap()
    {
        var delays = new List<TimeSpan>();
        var calls = 0;
        var result = await NoDelay.Policy(delays).ExecuteAsync(_ =>
        {
            calls++;
            return calls switch
            {
                1 => throw new FlowiseApiException(FlowiseErrorKind.RateLimited, "x", 429, TimeSpan.FromSeconds(5)),
                2 => throw new FlowiseApiException(FlowiseErrorKind.RateLimited, "x", 429, TimeSpan.FromMinutes(10)),
                _ => Task.FromResult(42),
            };
        }, TestContext.Current.CancellationToken);
        Assert.Equal(42, result);
        Assert.Equal([TimeSpan.FromSeconds(5), RetryPolicy.MaxRetryAfter], delays);
    }

    [Fact]
    public async Task Cancellation_StopsRetries()
    {
        using var cts = new CancellationTokenSource();
        var calls = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NoDelay.Policy([]).ExecuteAsync<int>(_ =>
        {
            calls++;
            cts.Cancel();
            throw new FlowiseApiException(FlowiseErrorKind.ServerError, "x", 502);
        }, cts.Token));
        Assert.Equal(1, calls);
    }
}
