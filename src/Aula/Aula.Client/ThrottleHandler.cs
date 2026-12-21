using System.Diagnostics;

namespace Aula.Client;

/// <summary>Starts requests at least <paramref name="minimumGap"/> apart, so we don't overuse Aula's API.</summary>
internal sealed class ThrottleHandler(TimeSpan minimumGap, HttpMessageHandler innerHandler) : DelegatingHandler(innerHandler)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long? _lastStart;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_lastStart is { } lastStart && minimumGap - Stopwatch.GetElapsedTime(lastStart) is { Ticks: > 0 } wait)
            {
                await Task.Delay(wait, cancellationToken);
            }

            _lastStart = Stopwatch.GetTimestamp();
        }
        finally
        {
            _ = _gate.Release(); // returns the previous count, not needed
        }

        return await base.SendAsync(request, cancellationToken);
    }
}
