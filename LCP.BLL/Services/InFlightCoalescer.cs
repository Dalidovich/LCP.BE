namespace LCP.BLL.Services;

internal sealed class InFlightCoalescer<T> where T : class
{
    private sealed class Flight
    {
        public readonly CancellationTokenSource Cancellation = new();
        public readonly TaskCompletionSource<T?> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Waiters;
        public bool Abandoned;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Flight> _inFlight = new();

    public async Task<T?> RunAsync(string key, Func<CancellationToken, Task<T?>> factory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var flight = Join(key, out var isLeader);
        if (isLeader)
            _ = ExecuteAsync(key, flight, factory);

        try
        {
            return await flight.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Leave(flight);
        }
    }

    private Flight Join(string key, out bool isLeader)
    {
        lock (_gate)
        {
            if (_inFlight.TryGetValue(key, out var existing) && !existing.Abandoned)
            {
                existing.Waiters++;
                isLeader = false;
                return existing;
            }

            var flight = new Flight { Waiters = 1 };
            _inFlight[key] = flight;
            isLeader = true;
            return flight;
        }
    }

    private void Leave(Flight flight)
    {
        lock (_gate)
        {
            flight.Waiters--;
            if (flight.Waiters > 0 || flight.Completion.Task.IsCompleted) return;
            flight.Abandoned = true;
        }

        flight.Cancellation.Cancel();
    }

    private async Task ExecuteAsync(string key, Flight flight, Func<CancellationToken, Task<T?>> factory)
    {
        try
        {
            var result = await factory(flight.Cancellation.Token).ConfigureAwait(false);
            flight.Completion.TrySetResult(result);
        }
        catch (OperationCanceledException) when (flight.Cancellation.IsCancellationRequested)
        {
            flight.Completion.TrySetCanceled(flight.Cancellation.Token);
        }
        catch (Exception ex)
        {
            flight.Completion.TrySetException(ex);
        }
        finally
        {
            lock (_gate)
            {
                if (_inFlight.TryGetValue(key, out var current) && ReferenceEquals(current, flight))
                    _inFlight.Remove(key);
            }
        }
    }
}
