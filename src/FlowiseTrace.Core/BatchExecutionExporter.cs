namespace FlowiseTrace.Core;

public enum BatchPhase
{
    Listing,
    Downloading,
}

public readonly record struct BatchProgress(BatchPhase Phase, int Completed, int Total, int Saved, int Failed);

public sealed record BatchItemFailure(int Index, Guid ExecutionId, string Message);

public sealed class BatchExportResult
{
    public required int Requested { get; init; }

    /// <summary>Number of unique execution IDs selected from the listing (at most <see cref="Requested"/>).</summary>
    public required int Selected { get; init; }

    public required int Saved { get; init; }

    public required int Failed { get; init; }

    public bool Cancelled { get; init; }

    /// <summary>Batch folder, or null when no execution was saved (no empty folder is created).</summary>
    public string? FolderPath { get; init; }

    public string? AgentflowName { get; init; }

    /// <summary>The "total" reported by the last listing page, if any.</summary>
    public int? AvailableTotal { get; init; }

    /// <summary>The listing stopped before it could confirm that all available executions were seen.</summary>
    public bool ListingIncomplete { get; init; }

    /// <summary>Saved executions whose executionData could not be expanded (kept as received).</summary>
    public int WarningCount { get; init; }

    public IReadOnlyList<BatchItemFailure> Failures { get; init; } = [];

    /// <summary>Failure that stopped the whole batch (authorization, connectivity, file system …).</summary>
    public string? SystemError { get; init; }

    public FlowiseErrorKind? SystemErrorKind { get; init; }
}

/// <summary>
/// Agentflow batch: lists the latest executions of one Agentflow (Flowise order: updatedDate DESC), fixes the list of
/// unique IDs, then downloads every execution detail with bounded concurrency and saves one JSON file per execution.
/// </summary>
public sealed class BatchExecutionExporter
{
    public const int MaxPageSize = 50;
    public const int MaxConcurrency = 3;
    /// <summary>Pages allowed beyond the minimum needed, to absorb records shifting between pages.</summary>
    public const int ExtraPageBudget = 3;

    private readonly FlowiseClient _client;
    private readonly ExecutionFileStore _store;
    private readonly RetryPolicy _retry;
    private readonly Func<DateTimeOffset> _clock;

    public BatchExecutionExporter(FlowiseClient client, ExecutionFileStore store, RetryPolicy? retry = null, Func<DateTimeOffset>? clock = null)
    {
        _client = client;
        _store = store;
        _retry = retry ?? RetryPolicy.Default;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <exception cref="ExportFileException">The executions folder is not writable (checked before any request).</exception>
    public async Task<BatchExportResult> ExportAsync(Guid agentflowId, int requested, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(requested, 1);
        _store.EnsureWritable();
        var startedAt = _clock();
        progress?.Report(new BatchProgress(BatchPhase.Listing, 0, 0, 0, 0));

        CollectedIds listing;
        try
        {
            listing = await CollectIdsAsync(agentflowId, requested, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new BatchExportResult { Requested = requested, Selected = 0, Saved = 0, Failed = 0, Cancelled = true };
        }
        catch (FlowiseApiException ex)
        {
            return new BatchExportResult
            {
                Requested = requested, Selected = 0, Saved = 0, Failed = 0, SystemError = ex.Message, SystemErrorKind = ex.Kind,
            };
        }

        if (listing.Ids.Count == 0)
        {
            return new BatchExportResult
            {
                Requested = requested, Selected = 0, Saved = 0, Failed = 0, AgentflowName = listing.AgentflowName,
                AvailableTotal = listing.Total, ListingIncomplete = listing.Incomplete,
            };
        }

        var folder = _store.CreateBatchFolder(startedAt, listing.AgentflowName ?? string.Empty, agentflowId, requested);
        var items = listing.Ids.Select((id, i) => (Index: i + 1, Id: id)).ToArray();
        var total = items.Length;
        var failures = new List<BatchItemFailure>();
        var gate = new Lock();
        int saved = 0, failed = 0, completed = 0, warnings = 0;
        string? systemError = null;
        FlowiseErrorKind? systemKind = null;

        progress?.Report(new BatchProgress(BatchPhase.Downloading, 0, total, 0, 0));
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        void Stop(string message, FlowiseErrorKind? kind)
        {
            lock (gate)
            {
                if (systemError is null)
                {
                    systemError = message;
                    systemKind = kind;
                }
            }

            abort.Cancel();
        }

        void Complete(bool ok, BatchItemFailure? failure, bool warning)
        {
            lock (gate)
            {
                completed++;
                if (ok)
                {
                    saved++;
                    if (warning)
                    {
                        warnings++;
                    }
                }
                else if (failure is not null)
                {
                    failed++;
                    failures.Add(failure);
                }

                progress?.Report(new BatchProgress(BatchPhase.Downloading, completed, total, saved, failed));
            }
        }

        var options = new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrency, CancellationToken = abort.Token };
        try
        {
            await Parallel.ForEachAsync(items, options, async (item, token) =>
            {
                try
                {
                    var response = await _retry.ExecuteAsync(t => _client.GetExecutionAsync(item.Id, t), token).ConfigureAwait(false);
                    var execution = ExecutionNormalizer.Normalize(response);
                    if (!FlowiseIds.SameId(execution.Id, item.Id))
                    {
                        throw new ExecutionValidationException("Flowise returned a different execution than requested.");
                    }

                    if (!FlowiseIds.SameId(execution.AgentflowId, agentflowId))
                    {
                        throw new ExecutionValidationException(execution.AgentflowId is null
                            ? "The execution does not state its Agentflow; it was not saved."
                            : "The execution belongs to a different Agentflow; it was not saved.");
                    }

                    await folder.WriteAsync(item.Index, item.Id, execution.ToUtf8Json(), token).ConfigureAwait(false);
                    Complete(true, null, execution.Warning is not null);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    // Cancelled by the user or stopped by a systemic failure: not counted as a failed execution.
                }
                catch (FlowiseApiException ex) when (ex.IsSystemic)
                {
                    Stop(ex.Message, ex.Kind);
                }
                catch (FlowiseApiException ex)
                {
                    Complete(false, new BatchItemFailure(item.Index, item.Id, ex.Message), false);
                }
                catch (ExecutionValidationException ex)
                {
                    Complete(false, new BatchItemFailure(item.Index, item.Id, ex.Message), false);
                }
                catch (ExportFileException ex)
                {
                    Stop(ex.Message, null);
                }
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (abort.IsCancellationRequested)
        {
            // Scheduling stopped; in-flight requests were cancelled through the same token.
        }

        failures.Sort((a, b) => a.Index.CompareTo(b.Index));
        return new BatchExportResult
        {
            Requested = requested,
            Selected = total,
            Saved = saved,
            Failed = failed,
            Cancelled = cancellationToken.IsCancellationRequested && systemError is null,
            FolderPath = folder.CreatedPath,
            AgentflowName = listing.AgentflowName,
            AvailableTotal = listing.Total,
            ListingIncomplete = listing.Incomplete,
            WarningCount = warnings,
            Failures = failures,
            SystemError = systemError,
            SystemErrorKind = systemKind,
        };
    }

    internal sealed record CollectedIds(IReadOnlyList<Guid> Ids, string? AgentflowName, int? Total, bool Incomplete);

    /// <summary>
    /// Pages through GET /api/v1/executions?agentflowId=… until enough unique IDs are collected or the listing ends.
    /// The number of requests is bounded by ceil(requested / pageSize) + <see cref="ExtraPageBudget"/>; repeated pages
    /// and pages without new IDs stop the loop.
    /// </summary>
    internal async Task<CollectedIds> CollectIdsAsync(Guid agentflowId, int requested, CancellationToken cancellationToken)
    {
        var pageSize = Math.Min(MaxPageSize, requested);
        var maxRequests = ((requested + pageSize - 1) / pageSize) + ExtraPageBudget;
        var ids = new List<Guid>(Math.Min(requested, 1000));
        var seen = new HashSet<Guid>();
        string? name = null;
        int? total = null;
        var exhausted = false;
        var pagesWithoutProgress = 0;
        IReadOnlyList<Guid>? previousPage = null;

        for (var page = 1; page <= maxRequests && ids.Count < requested; page++)
        {
            var currentPage = page;
            var result = await _retry.ExecuteAsync(t => _client.ListExecutionsAsync(agentflowId, currentPage, pageSize, t), cancellationToken)
                .ConfigureAwait(false);
            total = result.Total ?? total;

            foreach (var item in result.Items)
            {
                if (item.AgentflowId is not null && !FlowiseIds.SameId(item.AgentflowId, agentflowId))
                {
                    throw new FlowiseApiException(FlowiseErrorKind.CrossAgentflow,
                        "Flowise returned executions of a different Agentflow. Nothing was downloaded.");
                }

                name ??= item.AgentflowName;
            }

            if (result.Items.Count == 0)
            {
                exhausted = true;
                break;
            }

            var pageIds = result.Items.Select(i => i.Id).ToArray();
            if (previousPage is not null && pageIds.SequenceEqual(previousPage))
            {
                break; // The server returned the same page again (pagination ignored).
            }

            var added = 0;
            foreach (var id in pageIds)
            {
                if (ids.Count >= requested)
                {
                    break;
                }

                if (seen.Add(id))
                {
                    ids.Add(id);
                    added++;
                }
            }

            pagesWithoutProgress = added == 0 ? pagesWithoutProgress + 1 : 0;
            if (pagesWithoutProgress >= 2)
            {
                break;
            }

            if (result.Items.Count < pageSize || (total is int t && (long)page * pageSize >= t))
            {
                exhausted = true;
                break;
            }

            previousPage = pageIds;
        }

        var incomplete = ids.Count < requested && (!exhausted || (total is int available && available > ids.Count));
        return new CollectedIds(ids, name, total, incomplete);
    }
}
