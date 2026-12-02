namespace FlowiseTrace.Core;

public enum ConnectionCheckStatus
{
    Success,
    InvalidCredentials,
    AccessDenied,
    Failed,
}

public sealed record ConnectionCheckResult(ConnectionCheckStatus Status, string Message)
{
    public bool IsSuccess => Status == ConnectionCheckStatus.Success;
}

/// <summary>
/// Connect check: proves that the credential can read executions, with one minimal read-only request and no file
/// output. Preferred: the Agentflow-filtered list with limit=1. Alternative: the detail of a known execution.
/// </summary>
public static class ConnectionVerifier
{
    public static async Task<ConnectionCheckResult> VerifyWithAgentflowAsync(FlowiseClient client, Guid agentflowId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        try
        {
            await client.ListExecutionsAsync(agentflowId, page: 1, limit: 1, cancellationToken).ConfigureAwait(false);
            return new ConnectionCheckResult(ConnectionCheckStatus.Success, "Connection successful");
        }
        catch (FlowiseApiException ex)
        {
            return Map(ex);
        }
    }

    public static async Task<ConnectionCheckResult> VerifyWithExecutionAsync(FlowiseClient client, Guid executionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        try
        {
            await client.GetExecutionAsync(executionId, cancellationToken).ConfigureAwait(false);
            return new ConnectionCheckResult(ConnectionCheckStatus.Success, "Connection successful");
        }
        catch (FlowiseApiException ex) when (ex.Kind == FlowiseErrorKind.NotFound)
        {
            // Authentication and the executions permission are checked before the lookup, so access is confirmed.
            return new ConnectionCheckResult(ConnectionCheckStatus.Success, "Connection successful · execution not found");
        }
        catch (FlowiseApiException ex)
        {
            return Map(ex);
        }
    }

    internal static ConnectionCheckResult Map(FlowiseApiException ex) => ex.Kind switch
    {
        FlowiseErrorKind.Unauthorized => new(ConnectionCheckStatus.InvalidCredentials, "Invalid credentials"),
        FlowiseErrorKind.Forbidden => new(ConnectionCheckStatus.AccessDenied, "Execution access denied"),
        _ => new(ConnectionCheckStatus.Failed, "Connection failed · " + ex.Message),
    };
}
