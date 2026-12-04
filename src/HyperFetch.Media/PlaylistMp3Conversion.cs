using HyperFetch.Core.Media;

namespace HyperFetch.Media;

public sealed record PlaylistMp3Conversion(
    MediaItem Video,
    string? FilePath,
    Exception? Error)
{
    public bool Succeeded => FilePath is not null;
}

public enum PlaylistMp3ProgressState
{
    Downloading,
    Completed,
    Failed
}

public sealed record PlaylistMp3Progress(
    MediaItem Video,
    int CompletedCount,
    int TotalCount,
    PlaylistMp3ProgressState State,
    string? FilePath = null,
    Exception? Error = null);
