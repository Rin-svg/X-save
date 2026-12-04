namespace HyperFetch.Core.Downloads;

public sealed record DownloadSchedule(
    Uri Source,
    DateTimeOffset StartAt,
    DateTimeOffset? StopAt = null)
{
    public bool ShouldStart(DateTimeOffset now) =>
        now >= StartAt && (StopAt is null || now <= StopAt.Value);

    public bool ShouldStop(DateTimeOffset now) =>
        StopAt is not null && now >= StopAt.Value;
}
