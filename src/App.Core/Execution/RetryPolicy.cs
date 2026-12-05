namespace AutoUpdater.Core.Execution;

/// <summary>
/// Exponential-backoff retry for transient failures (network blips, "another install in progress").
/// The delay function is injectable so tests run instantly.
/// </summary>
public sealed class RetryPolicy
{
    private readonly Func<TimeSpan, CancellationToken, Task> delay;

    public RetryPolicy(int maxAttempts = 3, TimeSpan? baseDelay = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAttempts, 1);
        MaxAttempts = maxAttempts;
        BaseDelay = baseDelay ?? TimeSpan.FromSeconds(2);
        this.delay = delay ?? Task.Delay;
    }

    public int MaxAttempts { get; }

    public TimeSpan BaseDelay { get; }

    /// <summary>Delay before attempt <paramref name="attempt"/> (2..N): base * 2^(attempt-2).</summary>
    public TimeSpan GetDelay(int attempt) => TimeSpan.FromMilliseconds(BaseDelay.TotalMilliseconds * Math.Pow(2, Math.Max(0, attempt - 2)));

    /// <summary>
    /// Runs <paramref name="action"/> until it succeeds, <paramref name="shouldRetry"/> returns false, or attempts run out.
    /// Returns the last result and the number of attempts made.
    /// </summary>
    public async Task<(T Result, int Attempts)> ExecuteAsync<T>(
        Func<int, CancellationToken, Task<T>> action,
        Func<T, bool> shouldRetry,
        Action<int, TimeSpan>? onRetry,
        CancellationToken cancellationToken)
    {
        var attempt = 1;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await action(attempt, cancellationToken).ConfigureAwait(false);
            if (attempt >= MaxAttempts || !shouldRetry(result))
            {
                return (result, attempt);
            }

            attempt++;
            var wait = GetDelay(attempt);
            onRetry?.Invoke(attempt, wait);
            await delay(wait, cancellationToken).ConfigureAwait(false);
        }
    }
}
