namespace Tagr.Core.Providers;

/// <summary>
/// Spaces out requests to respect a provider's rate limit, however many threads are matching at once.
/// </summary>
public sealed class RequestThrottle(TimeSpan minInterval)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _next = DateTime.MinValue;

    public async Task WaitAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var wait = _next - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            _next = DateTime.UtcNow + minInterval;
        }
        finally
        {
            _gate.Release();
        }
    }
}
