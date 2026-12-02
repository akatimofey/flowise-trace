using System.Globalization;

namespace FlowiseTrace.Core;

/// <summary>Base URL normalization and construction of the two read-only endpoints the app uses.</summary>
public static class FlowiseUrls
{
    /// <summary>
    /// Normalizes a user-entered Flowise Base URL. Keeps a reverse-proxy path prefix, removes a trailing slash or
    /// a pasted "/api/v1" suffix, and requires HTTPS except for loopback hosts (local testing).
    /// The result always ends with "/" so relative endpoint paths keep the prefix.
    /// </summary>
    public static bool TryNormalizeBaseUrl(string? input, out Uri? baseUri, out string? error)
    {
        baseUri = null;
        error = null;
        var text = input?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            error = "Enter the Flowise Base URL.";
            return false;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || string.IsNullOrEmpty(uri.Host))
        {
            error = "Enter a valid Base URL, for example https://flowise.example.com.";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "The Base URL must not contain a user name or password.";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            error = "The Base URL must not contain a query string or fragment.";
            return false;
        }

        if (uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback)
        {
            error = "Use an HTTPS URL. Plain HTTP is allowed only for localhost.";
            return false;
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/api/v1", StringComparison.OrdinalIgnoreCase))
        {
            path = path[..^"/api/v1".Length];
        }

        baseUri = new Uri(uri.GetLeftPart(UriPartial.Authority) + path + "/", UriKind.Absolute);
        return true;
    }

    public static Uri Execution(Uri baseUri, Guid executionId) =>
        new(baseUri, "api/v1/executions/" + executionId.ToString("D"));

    public static Uri ExecutionList(Uri baseUri, Guid agentflowId, int page, int limit) =>
        new(baseUri, string.Create(CultureInfo.InvariantCulture,
            $"api/v1/executions?agentflowId={agentflowId:D}&page={page}&limit={limit}"));

    public static bool SameOrigin(Uri a, Uri b) =>
        string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.IdnHost, b.IdnHost, StringComparison.OrdinalIgnoreCase)
        && a.Port == b.Port;

    public static string Origin(Uri uri) => uri.GetLeftPart(UriPartial.Authority);
}
