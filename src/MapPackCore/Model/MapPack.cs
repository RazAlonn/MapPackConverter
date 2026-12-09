namespace MapPackCore;

/// <summary>Format-neutral map pack produced by any reader and consumed by any writer.</summary>
public sealed record MapPack
{
    public MapFormat SourceFormat { get; init; }
    public string FormatDetail { get; init; } = string.Empty;
    public uint? BinSize { get; init; }
    public IReadOnlyList<MapEntry> Maps { get; init; } = [];
    public IReadOnlyList<SkippedItem> Skipped { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];
    public int TotalItemsSeen { get; init; }
    public IReadOnlyDictionary<string, int> OtherItems { get; init; } = new Dictionary<string, int>();
}

/// <summary>Result of reading a map pack from raw bytes.</summary>
public sealed record ReadResult
{
    public bool IsSuccess => Error is null && Pack is not null;
    public string? Error { get; init; }
    public MapPack? Pack { get; init; }
    public IReadOnlyList<SkippedItem> Skipped => Pack?.Skipped ?? [];
    public IReadOnlyList<string> Notes => Pack?.Notes ?? [];

    public static ReadResult Ok(MapPack pack) => new() { Pack = pack };

    public static ReadResult Fail(string error) => new() { Error = error };
}

/// <summary>Result of serializing a map pack to raw bytes.</summary>
public sealed record WriteResult
{
    public bool IsSuccess => Error is null && Bytes is not null;
    public string? Error { get; init; }
    public byte[]? Bytes { get; init; }
    public IReadOnlyList<SkippedItem> Skipped { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];

    public static WriteResult Ok(
        byte[] bytes,
        IReadOnlyList<SkippedItem>? skipped = null,
        IReadOnlyList<string>? notes = null) =>
        new()
        {
            Bytes = bytes,
            Skipped = skipped ?? [],
            Notes = notes ?? [],
        };

    public static WriteResult Fail(
        string error,
        IReadOnlyList<SkippedItem>? skipped = null,
        IReadOnlyList<string>? notes = null) =>
        new()
        {
            Error = error,
            Skipped = skipped ?? [],
            Notes = notes ?? [],
        };
}
