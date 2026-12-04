namespace FavGCalSchedulerClone.Core.Services;

/// <summary>Provides cancellation and latest-wins publication checks for a dialog's search and page requests.</summary>
public sealed class LatestSearchRequestCoordinator : IDisposable
{
    private readonly object _gate = new();
    private long _generation;
    private CancellationTokenSource? _active;
    private bool _disposed;

    public Request Begin()
    {
        CancellationTokenSource? previous;
        Request request;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            previous = _active;
            var source = new CancellationTokenSource();
            _active = source;
            request = new Request(this, source, ++_generation);
        }

        Cancel(previous);
        return request;
    }

    public void Invalidate()
    {
        CancellationTokenSource? previous;
        lock (_gate)
        {
            if (_disposed) return;
            previous = _active;
            _active = null;
            _generation++;
        }

        Cancel(previous);
    }

    public void Dispose()
    {
        CancellationTokenSource? previous;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            previous = _active;
            _active = null;
            _generation++;
        }

        Cancel(previous);
    }

    private bool IsCurrent(Request request)
    {
        lock (_gate)
        {
            return !_disposed
                && request.Generation == _generation
                && ReferenceEquals(_active, request.Source)
                && !request.IsReleased
                && !request.Token.IsCancellationRequested;
        }
    }

    private void Release(Request request)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_active, request.Source)) _active = null;
        }
        request.Source.Dispose();
    }

    private static void Cancel(CancellationTokenSource? source)
    {
        if (source is null) return;
        try { source.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    public sealed class Request : IDisposable
    {
        private readonly LatestSearchRequestCoordinator _owner;
        private readonly CancellationToken _token;
        private int _released;

        internal Request(LatestSearchRequestCoordinator owner, CancellationTokenSource source, long generation)
        {
            _owner = owner;
            Source = source;
            _token = source.Token;
            Generation = generation;
        }

        internal CancellationTokenSource Source { get; }
        internal long Generation { get; }
        internal bool IsReleased => Volatile.Read(ref _released) != 0;
        public CancellationToken Token => _token;
        public bool IsCurrent => _owner.IsCurrent(this);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            _owner.Release(this);
        }
    }
}
