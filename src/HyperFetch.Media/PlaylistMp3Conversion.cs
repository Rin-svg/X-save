using HyperFetch.Core.Media;

namespace HyperFetch.Media;

public sealed record PlaylistMp3Conversion(
    MediaItem Video,
    string? FilePath,
    Exception? Error)
{
    public bool Succeeded => FilePath is not null;
}

public sealed record PlaylistMp3Progress(
    MediaItem Video,
    int Completed,
    int Total,
    string Status,
    long BytesReceived = 0,
    long? TotalBytes = null,
    string? FilePath = null,
    Exception? Error = null);
