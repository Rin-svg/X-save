using HyperFetch.Core.Media;
using YoutubeExplode.Playlists;
using YoutubeExplode.Videos;

namespace HyperFetch.Media;

public static class YoutubeSourceParser
{
    private const int MaximumUrlLength = 2048;
    private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "youtube.com",
        "www.youtube.com",
        "m.youtube.com",
        "music.youtube.com",
        "youtu.be"
    };

    public static MediaSource Parse(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaximumUrlLength ||
            !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) ||
            !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !AllowedHosts.Contains(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.Port != 443)
        {
            throw InvalidSource();
        }

        var pathSegments = uri.AbsolutePath
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.UnescapeDataString)
            .ToArray();
        var playlistId = GetQueryParameter(uri, "list");
        if (playlistId is not null)
        {
            var isPlaylistPath = IsPlaylistPath(uri, pathSegments);
            var validPlaylistId = PlaylistId.TryParse(playlistId);
            if (!isPlaylistPath || validPlaylistId is null || !IsValidPlaylistId(playlistId))
            {
                throw InvalidSource();
            }

            return new MediaSource(validPlaylistId.Value.ToString(), MediaSourceKind.Playlist);
        }

        var videoId = uri.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase)
            ? pathSegments.FirstOrDefault()
            : GetVideoIdFromYoutubePath(pathSegments, uri);

        if (videoId is not null &&
            IsValidVideoId(videoId) &&
            VideoId.TryParse(videoId) is { } validVideoId)
        {
            return new MediaSource(validVideoId.ToString(), MediaSourceKind.Video);
        }

        throw InvalidSource();
    }

    private static bool IsPlaylistPath(Uri uri, string[] segments)
    {
        if (uri.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase))
        {
            return segments.Length == 1;
        }

        return segments.Length == 1 &&
                (segments[0].Equals("playlist", StringComparison.OrdinalIgnoreCase) ||
                 segments[0].Equals("watch", StringComparison.OrdinalIgnoreCase)) ||
            segments.Length == 2 &&
                (segments[0].Equals("shorts", StringComparison.OrdinalIgnoreCase) ||
                 segments[0].Equals("embed", StringComparison.OrdinalIgnoreCase) ||
                 segments[0].Equals("live", StringComparison.OrdinalIgnoreCase));
    }

    private static string? GetVideoIdFromYoutubePath(string[] segments, Uri uri)
    {
        if (segments.Length == 1 &&
            segments[0].Equals("watch", StringComparison.OrdinalIgnoreCase))
        {
            return GetQueryParameter(uri, "v");
        }

        if (segments.Length == 2 &&
            (segments[0].Equals("shorts", StringComparison.OrdinalIgnoreCase) ||
             segments[0].Equals("embed", StringComparison.OrdinalIgnoreCase) ||
             segments[0].Equals("live", StringComparison.OrdinalIgnoreCase)))
        {
            return segments[1];
        }

        return null;
    }

    private static string? GetQueryParameter(Uri uri, string parameterName)
    {
        string? value = null;
        foreach (var parameter in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = parameter.IndexOf('=');
            var key = separator < 0 ? parameter : parameter[..separator];
            if (!Uri.UnescapeDataString(key.Replace('+', ' '))
                .Equals(parameterName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (value is not null)
            {
                throw InvalidSource();
            }

            value = separator < 0
                ? string.Empty
                : Uri.UnescapeDataString(parameter[(separator + 1)..].Replace('+', ' '));
        }

        return value;
    }

    internal static bool IsValidVideoId(string? id) =>
        id is { Length: 11 } && id.All(IsAsciiIdCharacter);

    internal static bool IsValidPlaylistId(string? id) =>
        id is { Length: >= 2 and <= 128 } && id.All(IsAsciiIdCharacter);

    private static bool IsAsciiIdCharacter(char character) =>
        character is >= 'A' and <= 'Z' or
            >= 'a' and <= 'z' or
            >= '0' and <= '9' or
            '_' or '-';

    private static ArgumentException InvalidSource() =>
        new("Le lien doit être une URL HTTPS valide de vidéo ou de playlist YouTube.");
}
