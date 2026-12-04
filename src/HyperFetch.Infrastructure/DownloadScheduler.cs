using HyperFetch.Core.Downloads;

namespace HyperFetch.Infrastructure;

public sealed class DownloadScheduler : IDisposable
{
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Func<Uri, CancellationToken, Task> _startAsync;
    private readonly Action _stop;
    private readonly TimeSpan _pollInterval;
    private Task? _loop;
    private DownloadSchedule? _schedule;

    public DownloadScheduler(
        Func<Uri, CancellationToken, Task> startAsync,
        Action stop,
        TimeSpan? pollInterval = null)
    {
        _startAsync = startAsync ?? throw new ArgumentNullException(nameof(startAsync));
        _stop = stop ?? throw new ArgumentNullException(nameof(stop));
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(1);
    }

    public void SetSchedule(DownloadSchedule? schedule)
    {
        _schedule = schedule;
        _loop ??= RunAsync(_shutdown.Token);
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var started = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            var schedule = _schedule;
            var now = DateTimeOffset.Now;
            if (schedule is not null)
            {
                if (!started && schedule.ShouldStart(now))
                {
                    started = true;
                    await _startAsync(schedule.Source, cancellationToken).ConfigureAwait(false);
                }

                if (started && schedule.ShouldStop(now))
                {
                    _stop();
                    started = false;
                    _schedule = null;
                }
            }

            await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        _shutdown.Cancel();
        _shutdown.Dispose();
    }
}
