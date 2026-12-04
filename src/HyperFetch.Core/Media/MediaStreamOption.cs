namespace HyperFetch.Core.Media;

public sealed record MediaStreamOption(
    string Id,
    MediaStreamKind Kind,
    string Container,
    string Codec,
    long BitrateBitsPerSecond,
    long SizeBytes,
    string? Quality,
    int? Width,
    int? Height);
