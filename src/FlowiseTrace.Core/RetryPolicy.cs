namespace FlowiseTrace.Core;

/// <summary>
/// Bounded retry for transient failures (HTTP 429/502/503/504, interrupted connections): at most two extra attempts,
/// honoring Retry-After up to <see cref="MaxRetryAfter"/>. Authorization, permission, not-found and malformed
/// responses are never retried.
/// </summary>
public sealed class RetryPolicy
{
    public const int MaxRetries = 2;
    public static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];

    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public RetryPolicy(Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _delay = delay ?? Task.Delay;
    }

    public static RetryPolicy Default { get; } = new();

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await action(cancellationToken).ConfigureAwait(false);
            }
            catch (FlowiseApiException ex) when (ex.IsTransient && attempt < MaxRetries)
            {
                await _delay(GetDelay(ex, attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    internal static TimeSpan GetDelay(FlowiseApiException ex, int attempt)
    {
        if (ex.RetryAfter is { } retryAfter)
        {
            if (retryAfter < TimeSpan.Zero)
            {
                return TimeSpan.Zero;
            }

            return retryAfter > MaxRetryAfter ? MaxRetryAfter : retryAfter;
        }

        return Backoff[Math.Min(attempt, Backoff.Length - 1)];
    }
}
