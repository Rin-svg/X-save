using HyperFetch.Core.Downloads;
using HyperFetch.Infrastructure;

namespace HyperFetch.Infrastructure.Tests;

public sealed class DownloadSchedulerTests
{
    [Fact]
    public async Task SchedulerStartsAtStartTimeAndStopsAtStopTime()
    {
        var started = false;
        var stopped = false;
        using var scheduler = new DownloadScheduler(
            (_, _) =>
            {
                started = true;
                return Task.CompletedTask;
            },
            () => stopped = true,
            TimeSpan.FromMilliseconds(10));
        var now = DateTimeOffset.Now;
        scheduler.SetSchedule(new DownloadSchedule(
            new Uri("https://example.com/file.zip"),
            now.AddMilliseconds(-10),
            now.AddMilliseconds(40)));

        await Task.Delay(100);
        Assert.True(started);
        Assert.True(stopped);
    }
}
