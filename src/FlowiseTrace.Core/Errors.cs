namespace FlowiseTrace.Core;

/// <summary>Classified failure of a Flowise API request. Messages are user-facing and never contain credentials or response bodies.</summary>
public enum FlowiseErrorKind
{
    Unauthorized,
    Forbidden,
    NotFound,
    ApiNotFound,
    RateLimited,
    ServerError,
    HttpError,
    Redirect,
    NameResolution,
    Connectivity,
    Tls,
    Timeout,
    MalformedJson,
    NotJson,
    UnexpectedResponse,
    CrossAgentflow,
}

public sealed class FlowiseApiException : Exception
{
    public FlowiseApiException(FlowiseErrorKind kind, string message, int? statusCode = null, TimeSpan? retryAfter = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
        StatusCode = statusCode;
        RetryAfter = retryAfter;
    }

    public FlowiseErrorKind Kind { get; }

    public int? StatusCode { get; }

    public TimeSpan? RetryAfter { get; }

    /// <summary>Temporary failures worth a bounded retry: HTTP 429/502/503/504 and interrupted connections.</summary>
    public bool IsTransient => Kind switch
    {
        FlowiseErrorKind.RateLimited => true,
        FlowiseErrorKind.ServerError => StatusCode is 502 or 503 or 504,
        FlowiseErrorKind.Connectivity => true,
        _ => false,
    };

    /// <summary>Failures that affect every request of an operation, so a batch must stop instead of trying the next execution.</summary>
    public bool IsSystemic => Kind is FlowiseErrorKind.Unauthorized
        or FlowiseErrorKind.Forbidden
        or FlowiseErrorKind.Redirect
        or FlowiseErrorKind.NameResolution
        or FlowiseErrorKind.Connectivity
        or FlowiseErrorKind.Tls
        or FlowiseErrorKind.NotJson
        or FlowiseErrorKind.ApiNotFound
        or FlowiseErrorKind.CrossAgentflow;

    /// <summary>True when the failure says something about the saved connection settings (shown by the title bar indicator).</summary>
    public bool IsConnectionProblem => Kind is FlowiseErrorKind.Unauthorized
        or FlowiseErrorKind.Forbidden
        or FlowiseErrorKind.Redirect
        or FlowiseErrorKind.NameResolution
        or FlowiseErrorKind.Connectivity
        or FlowiseErrorKind.Tls
        or FlowiseErrorKind.NotJson
        or FlowiseErrorKind.ApiNotFound;
}

/// <summary>The response was valid JSON but is not the execution that was asked for (wrong ID or another Agentflow).</summary>
public sealed class ExecutionValidationException(string message) : Exception(message);

public enum ExportFileErrorKind
{
    Unwritable,
    PathTooLong,
    WriteFailed,
}

public sealed class ExportFileException(ExportFileErrorKind kind, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public ExportFileErrorKind Kind { get; } = kind;
}

public sealed class CredentialDecryptionException(string message, Exception? innerException = null) : Exception(message, innerException);
