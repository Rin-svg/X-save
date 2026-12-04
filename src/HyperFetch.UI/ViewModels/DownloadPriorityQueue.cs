namespace HyperFetch.UI.ViewModels;

internal sealed class DownloadPriorityQueue : IDisposable
{
    private readonly object _sync = new();
    private readonly List<DownloadEntryViewModel> _entries = [];
    private readonly HashSet<DownloadEntryViewModel> _queuedEntries = [];
    private readonly SemaphoreSlim _available = new(0);

    public bool TryEnqueue(DownloadEntryViewModel entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        lock (_sync)
        {
            if (!_queuedEntries.Add(entry))
            {
                return false;
            }

            _entries.Add(entry);
            _available.Release();
            return true;
        }
    }

    public async ValueTask<DownloadEntryViewModel> DequeueAsync(
        CancellationToken cancellationToken = default)
    {
        while (true)
        {
            await _available.WaitAsync(cancellationToken).ConfigureAwait(false);
            lock (_sync)
            {
                if (_entries.Count == 0)
                {
                    continue;
                }

                var highestPriorityIndex = 0;
                for (var index = 1; index < _entries.Count; index++)
                {
                    if (_entries[index].Priority > _entries[highestPriorityIndex].Priority)
                    {
                        highestPriorityIndex = index;
                    }
                }

                var entry = _entries[highestPriorityIndex];
                _entries.RemoveAt(highestPriorityIndex);
                _queuedEntries.Remove(entry);
                return entry;
            }
        }
    }

    public void Dispose() => _available.Dispose();
}
