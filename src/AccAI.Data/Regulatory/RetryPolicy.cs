using System.Net;

namespace AccAI.Data.Regulatory;

/// <summary>Retries temporary failures (network errors, timeouts, 408, 429, 5xx) with exponential backoff and jitter.</summary>
public sealed class RetryPolicy(int maxAttempts = 4, TimeSpan? baseDelay = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private readonly TimeSpan _base = baseDelay ?? TimeSpan.FromSeconds(2);
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public int MaxAttempts { get; } = Math.Max(1, maxAttempts);

    /// <summary>Raised before each retry with the attempt number and the error.</summary>
    public event Action<int, Exception>? Retrying;

    public static bool IsTransient(Exception e) => e switch
    {
        HttpRequestException { StatusCode: null } => true,
        HttpRequestException { StatusCode: HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests } => true,
        HttpRequestException { StatusCode: { } s } => (int)s >= 500,
        TaskCanceledException => true, // HttpClient timeout
        IOException => true,
        _ => false,
    };

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return await action(ct); }
            catch (Exception e) when (attempt < MaxAttempts && IsTransient(e) && !ct.IsCancellationRequested)
            {
                Retrying?.Invoke(attempt, e);
                var wait = TimeSpan.FromMilliseconds(_base.TotalMilliseconds * Math.Pow(2, attempt - 1) * (0.8 + Random.Shared.NextDouble() * 0.4));
                await _delay(wait, ct);
            }
        }
    }
}
