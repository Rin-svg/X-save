using HyperFetch.Core.Media;

namespace HyperFetch.Media;

public sealed record PlaylistMp3Conversion(
    MediaItem Video,
    string? FilePath,
    Exception? Error)
{
    public bool Succeeded => FilePath is not null;
}
