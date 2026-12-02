namespace FlowiseTrace.Core;

public sealed record SingleExportResult(
    string FilePath,
    bool Reused,
    string? State,
    int? EntryCount,
    string? Warning);

/// <summary>Downloads one execution, normalizes it and saves one JSON file.</summary>
public sealed class SingleExecutionExporter
{
    private readonly FlowiseClient _client;
    private readonly ExecutionFileStore _store;
    private readonly RetryPolicy _retry;
    private readonly Func<DateTimeOffset> _clock;

    public SingleExecutionExporter(FlowiseClient client, ExecutionFileStore store, RetryPolicy? retry = null, Func<DateTimeOffset>? clock = null)
    {
        _client = client;
        _store = store;
        _retry = retry ?? RetryPolicy.Default;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <exception cref="FlowiseApiException">Request failed.</exception>
    /// <exception cref="ExecutionValidationException">Flowise returned another execution.</exception>
    /// <exception cref="ExportFileException">The file could not be written.</exception>
    /// <exception cref="OperationCanceledException">Cancelled by the user.</exception>
    public async Task<SingleExportResult> ExportAsync(Guid executionId, CancellationToken cancellationToken)
    {
        _store.EnsureWritable();
        var response = await _retry.ExecuteAsync(token => _client.GetExecutionAsync(executionId, token), cancellationToken).ConfigureAwait(false);
        var execution = ExecutionNormalizer.Normalize(response);
        if (!FlowiseIds.SameId(execution.Id, executionId))
        {
            throw new ExecutionValidationException("Flowise returned a different execution than requested. Nothing was saved.");
        }

        var agentflowName = await ResolveAgentflowNameAsync(execution, cancellationToken).ConfigureAwait(false);
        var saved = await _store.SaveSingleAsync(execution, executionId, agentflowName, _clock(), cancellationToken).ConfigureAwait(false);
        return new SingleExportResult(saved.FilePath, saved.Reused, execution.State, execution.EntryCount, execution.Warning);
    }

    /// <summary>
    /// Agentflow name for the file name, or null. Order: <c>agentflow.name</c> of the detail response; otherwise
    /// <c>agentflow.name</c> of the newest execution of the same agentflowId, read with the filtered listing request that
    /// batch export uses (<c>limit=1</c>, one attempt, no retries). Failures are ignored: the file store then falls back
    /// to the agentflowId, or to the name without agentflow when the execution has no agentflowId.
    /// </summary>
    internal async Task<string?> ResolveAgentflowNameAsync(NormalizedExecution execution, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(execution.AgentflowName))
        {
            return execution.AgentflowName;
        }

        if (!FlowiseIds.TryParseUuid(execution.AgentflowId, out var agentflowId))
        {
            return null;
        }

        try
        {
            var page = await _client.ListExecutionsAsync(agentflowId, page: 1, limit: 1, cancellationToken).ConfigureAwait(false);
            var item = page.Items.FirstOrDefault(candidate => FlowiseIds.SameId(candidate.AgentflowId, agentflowId));
            return string.IsNullOrWhiteSpace(item?.AgentflowName) ? null : item.AgentflowName;
        }
        catch (FlowiseApiException)
        {
            // The name only decorates the file name; the execution itself is already downloaded and is saved anyway.
            return null;
        }
    }
}
