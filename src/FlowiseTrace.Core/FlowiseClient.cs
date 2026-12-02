using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FlowiseTrace.Core;

/// <summary>Base URL and credential of one Flowise environment. <see cref="ToString"/> never includes the credential.</summary>
public sealed class FlowiseConnection
{
    public FlowiseConnection(Uri baseUri, string credential)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        if (!CredentialRules.IsValid(credential))
        {
            throw new ArgumentException("The credential is empty or contains invalid characters.", nameof(credential));
        }

        BaseUri = baseUri;
        Credential = credential;
    }

    public Uri BaseUri { get; }

    public string Credential { get; }

    public override string ToString() => BaseUri.ToString();
}

public sealed record ExecutionListItem(Guid Id, string? AgentflowId, string? AgentflowName);

public sealed record ExecutionListPage(IReadOnlyList<ExecutionListItem> Items, int? Total);

/// <summary>
/// Read-only Flowise client: GET /api/v1/executions/{id} and GET /api/v1/executions?agentflowId=…&amp;page=…&amp;limit=….
/// Authentication: one API key or access token, sent as "Authorization: Bearer" and as "x-api-key".
/// Redirects are never followed, TLS validation is the platform default, every request has a finite timeout.
/// </summary>
public sealed class FlowiseClient : IDisposable
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(90);
    private const int ErrorBodyLimit = 16 * 1024;
    private static readonly string UserAgent = "FlowiseTrace/" + AppInfo.Version;

    private readonly HttpMessageInvoker _invoker;
    private readonly FlowiseConnection _connection;
    private readonly TimeSpan _timeout;

    public FlowiseClient(HttpMessageHandler handler, FlowiseConnection connection, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(connection);
        _invoker = new HttpMessageInvoker(handler, disposeHandler: false);
        _connection = connection;
        _timeout = timeout ?? DefaultTimeout;
    }

    public FlowiseConnection Connection => _connection;

    /// <summary>Handler for the app: no redirects, no cookies, system proxy, default certificate validation.</summary>
    public static SocketsHttpHandler CreateDefaultHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(30),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        // Windows sign-in for an authenticating corporate proxy (as browsers do). Never sent to Flowise itself.
        DefaultProxyCredentials = CredentialCache.DefaultCredentials,
    };

    public Task<JsonObject> GetExecutionAsync(Guid executionId, CancellationToken cancellationToken) =>
        SendAsync(FlowiseUrls.Execution(_connection.BaseUri, executionId), isDetail: true, cancellationToken);

    public async Task<ExecutionListPage> ListExecutionsAsync(Guid agentflowId, int page, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        var response = await SendAsync(FlowiseUrls.ExecutionList(_connection.BaseUri, agentflowId, page, limit), isDetail: false, cancellationToken)
            .ConfigureAwait(false);
        return ParseListPage(response);
    }

    public void Dispose() => _invoker.Dispose();

    internal static ExecutionListPage ParseListPage(JsonObject response)
    {
        if (!response.TryGetPropertyValue("data", out var dataNode) || dataNode is not JsonArray data)
        {
            throw Unexpected("Flowise returned an unexpected executions list.");
        }

        int? total = null;
        if (response.TryGetPropertyValue("total", out var totalNode) && totalNode is not null)
        {
            if (totalNode is not JsonValue totalValue || !totalValue.TryGetValue<long>(out var count) || count < 0)
            {
                throw Unexpected("Flowise returned an unexpected executions list.");
            }

            total = (int)Math.Min(count, int.MaxValue);
        }

        var items = new List<ExecutionListItem>(data.Count);
        foreach (var element in data)
        {
            if (element is not JsonObject item || !FlowiseIds.TryParseUuid(ExecutionJson.GetString(item, "id"), out var id))
            {
                throw Unexpected("Flowise returned an executions list entry without a valid ID.");
            }

            var name = item["agentflow"] is JsonObject agentflow ? ExecutionJson.GetString(agentflow, "name") : null;
            items.Add(new ExecutionListItem(id, ExecutionJson.GetString(item, "agentflowId"), string.IsNullOrWhiteSpace(name) ? null : name.Trim()));
        }

        return new ExecutionListPage(items, total);
    }

    private async Task<JsonObject> SendAsync(Uri uri, bool isDetail, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        var token = timeout.Token;

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd(UserAgent);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _connection.Credential);
        request.Headers.TryAddWithoutValidation("x-api-key", _connection.Credential);

        HttpResponseMessage response;
        try
        {
            response = await _invoker.SendAsync(request, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not FlowiseApiException)
        {
            throw MapTransportFailure(ex, cancellationToken);
        }

        using (response)
        {
            var status = (int)response.StatusCode;
            if (status is >= 300 and < 400)
            {
                throw new FlowiseApiException(FlowiseErrorKind.Redirect,
                    "Flowise redirected the request. Redirects are not followed; check the Base URL or a sign-in proxy.", status);
            }

            if (!response.IsSuccessStatusCode)
            {
                var body = await ReadErrorBodyAsync(response, token).ConfigureAwait(false);
                throw MapStatus(status, body, isDetail, GetRetryAfter(response));
            }

            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (mediaType is not null && mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
            {
                throw new FlowiseApiException(FlowiseErrorKind.NotJson,
                    "Flowise returned a web page instead of data. Check the Base URL or a sign-in proxy.", status);
            }

            JsonNode? node;
            try
            {
                var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                await using (stream.ConfigureAwait(false))
                {
                    node = await JsonNode.ParseAsync(stream, nodeOptions: null, documentOptions: ExecutionJson.DocumentOptions, token)
                        .ConfigureAwait(false);
                }
            }
            catch (JsonException ex)
            {
                throw new FlowiseApiException(FlowiseErrorKind.MalformedJson, "Flowise returned malformed JSON.", status, innerException: ex);
            }
            catch (Exception ex) when (ex is not FlowiseApiException)
            {
                throw MapTransportFailure(ex, cancellationToken);
            }

            return node as JsonObject
                ?? throw Unexpected(isDetail ? "Flowise returned an unexpected execution response." : "Flowise returned an unexpected executions list.");
        }
    }

    private static Exception MapTransportFailure(Exception ex, CancellationToken userToken)
    {
        if (ex is OperationCanceledException)
        {
            return userToken.IsCancellationRequested
                ? new OperationCanceledException("The operation was cancelled.", ex, userToken)
                : new FlowiseApiException(FlowiseErrorKind.Timeout, "Flowise did not respond in time.", innerException: ex);
        }

        if (ex is HttpRequestException http)
        {
            if (http.InnerException is AuthenticationException || http.HttpRequestError == HttpRequestError.SecureConnectionError)
            {
                return new FlowiseApiException(FlowiseErrorKind.Tls,
                    "Secure connection failed. The server certificate is not trusted or invalid.", innerException: ex);
            }

            return http.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => new FlowiseApiException(FlowiseErrorKind.NameResolution,
                    "Cannot resolve the Flowise host name. Check the Base URL and network.", innerException: ex),
                HttpRequestError.ProxyTunnelError => new FlowiseApiException(FlowiseErrorKind.Connectivity,
                    "Cannot connect through the proxy server.", innerException: ex),
                HttpRequestError.ConnectionError => new FlowiseApiException(FlowiseErrorKind.Connectivity,
                    "Cannot connect to Flowise. Check the Base URL and network.", innerException: ex),
                _ => new FlowiseApiException(FlowiseErrorKind.Connectivity,
                    "The connection to Flowise was interrupted.", innerException: ex),
            };
        }

        if (ex is IOException)
        {
            return new FlowiseApiException(FlowiseErrorKind.Connectivity, "The connection to Flowise was interrupted.", innerException: ex);
        }

        return ex;
    }

    private static FlowiseApiException MapStatus(int status, string body, bool isDetail, TimeSpan? retryAfter)
    {
        switch (status)
        {
            case 401:
                return new FlowiseApiException(FlowiseErrorKind.Unauthorized, "Invalid credentials. Check the API key in Settings.", status);
            case 403:
                return new FlowiseApiException(FlowiseErrorKind.Forbidden,
                    "Execution access denied. The API key has no permission to view executions.", status);
            case 404:
                return isDetail
                    ? new FlowiseApiException(FlowiseErrorKind.NotFound, "Execution not found.", status)
                    : new FlowiseApiException(FlowiseErrorKind.ApiNotFound,
                        "The executions API was not found. Check the Base URL and the Flowise version.", status);
            case 429:
                return new FlowiseApiException(FlowiseErrorKind.RateLimited, "Flowise rate limit reached. Try again later.", status, retryAfter);
        }

        // Upstream Flowise wraps "Execution <id> not found" into HTTP 500 (services/executions getExecutionById).
        if (status == 500 && isDetail && body.Contains("not found", StringComparison.OrdinalIgnoreCase))
        {
            return new FlowiseApiException(FlowiseErrorKind.NotFound, "Execution not found.", status);
        }

        if (status >= 500)
        {
            return new FlowiseApiException(FlowiseErrorKind.ServerError, $"Flowise server error (HTTP {status}).", status, retryAfter);
        }

        return new FlowiseApiException(FlowiseErrorKind.HttpError, $"Flowise rejected the request (HTTP {status}).", status);
    }

    /// <summary>Reads at most a few KB of an error body, only to classify the error. It is never shown or logged.</summary>
    private static async Task<string> ReadErrorBodyAsync(HttpResponseMessage response, CancellationToken token)
    {
        try
        {
            var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                var buffer = new byte[ErrorBodyLimit];
                var read = 0;
                int chunk;
                while (read < buffer.Length && (chunk = await stream.ReadAsync(buffer.AsMemory(read), token).ConfigureAwait(false)) > 0)
                {
                    read += chunk;
                }

                return Encoding.UTF8.GetString(buffer, 0, read);
            }
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException)
        {
            return string.Empty;
        }
    }

    private static TimeSpan? GetRetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta)
        {
            return delta;
        }

        if (header?.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }

    private static FlowiseApiException Unexpected(string message) => new(FlowiseErrorKind.UnexpectedResponse, message);
}
