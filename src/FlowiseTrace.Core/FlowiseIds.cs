namespace FlowiseTrace.Core;

public enum AgentflowInputError
{
    None,
    Empty,
    Invalid,
    BaseUrlMissing,
    OriginMismatch,
    NotCanvasUrl,
}

public readonly record struct AgentflowInput(Guid Id, AgentflowInputError Error, string? Message)
{
    public bool IsValid => Error == AgentflowInputError.None;
}

/// <summary>Parsing of Execution IDs and Agentflow IDs / Agentflow V2 canvas URLs.</summary>
public static class FlowiseIds
{
    /// <summary>Accepts only the canonical 8-4-4-4-12 UUID form (surrounding whitespace is ignored).</summary>
    public static bool TryParseUuid(string? text, out Guid id)
    {
        id = default;
        var value = text?.Trim();
        return value is { Length: 36 } && Guid.TryParseExact(value, "D", out id);
    }

    /// <summary>
    /// Accepts an Agentflow UUID or a full Agentflow V2 canvas URL ("{base}/v2/agentcanvas/{uuid}", optional trailing
    /// slash, query and fragment). A URL must belong to the configured Flowise origin and path prefix. Only the UUID is
    /// returned: the pasted URL is never used as a request target.
    /// </summary>
    public static AgentflowInput ParseAgentflow(string? text, Uri? configuredBaseUri)
    {
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return Fail(AgentflowInputError.Empty, "Enter an Agentflow ID or URL.");
        }

        if (TryParseUuid(value, out var id))
        {
            return new AgentflowInput(id, AgentflowInputError.None, null);
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return Fail(AgentflowInputError.Invalid, "Enter a valid Agentflow ID or Agentflow V2 canvas URL.");
        }

        if (configuredBaseUri is null)
        {
            return Fail(AgentflowInputError.BaseUrlMissing, "Set the Flowise Base URL in Settings to use Agentflow URLs.");
        }

        if (!FlowiseUrls.SameOrigin(uri, configuredBaseUri))
        {
            return Fail(AgentflowInputError.OriginMismatch,
                $"This URL points to a different server ({uri.Authority}). Configured Flowise: {configuredBaseUri.Authority}.");
        }

        var basePath = configuredBaseUri.AbsolutePath.TrimEnd('/');
        var path = uri.AbsolutePath;
        if (path.EndsWith('/'))
        {
            path = path[..^1];
        }

        var prefix = basePath + "/v2/agentcanvas/";
        if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && TryParseUuid(path[prefix.Length..], out id))
        {
            return new AgentflowInput(id, AgentflowInputError.None, null);
        }

        return Fail(AgentflowInputError.NotCanvasUrl, "This is not an Agentflow V2 canvas URL (…/v2/agentcanvas/<id>).");
    }

    public static bool SameId(string? value, Guid expected) =>
        Guid.TryParse(value, out var parsed) && parsed == expected;

    private static AgentflowInput Fail(AgentflowInputError error, string message) => new(Guid.Empty, error, message);
}
