using MapPackCore.Kp;

namespace MapPackCore;

/// <summary>Which of a map's names WinOLS shows as its Name and which as its ID.</summary>
public enum KpNaming
{
    /// <summary>Use <see cref="MapEntry.Name"/> as Name and <see cref="MapEntry.Id"/> (falling back to <see cref="MapEntry.Description"/>) as ID.</summary>
    AsIs,

    /// <summary>Swap Name and ID whenever a non-blank ID/description is present.</summary>
    SwapIfIdPresent,

    /// <summary>WinOLS A2L convention: Name = long description (or symbol when absent), ID = symbol.</summary>
    DescriptionAsName,
}

/// <summary>Options controlling WinOLS format-292 .kp generation and round-trip verification.</summary>
public sealed record KpWriteOptions(
    string Title,
    uint BinSize,
    KpNaming Naming = KpNaming.AsIs,
    ReadOnlyMemory<byte>? VerifyBin = null);

/// <summary>Result of serializing and round-trip verifying a WinOLS format-292 .kp file.</summary>
public sealed record KpWriteResult
{
    public bool IsSuccess => Error is null;
    public string? Error { get; init; }
    public byte[] Bytes { get; init; } = [];
    public int MapsWritten { get; init; }
    public int FreeEditableAxes { get; init; }
    public int OrdinalFallbackAxes { get; init; }
    public int ReplacedNonCp1252Chars { get; init; }
    public IReadOnlyList<SkippedItem> Skipped { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];

    internal static KpWriteResult Ok(
        byte[] bytes,
        int mapsWritten,
        int freeEditableAxes,
        int ordinalFallbackAxes,
        int replacedNonCp1252Chars,
        IReadOnlyList<SkippedItem> skipped,
        IReadOnlyList<string> notes) =>
        new()
        {
            Bytes = bytes,
            MapsWritten = mapsWritten,
            FreeEditableAxes = freeEditableAxes,
            OrdinalFallbackAxes = ordinalFallbackAxes,
            ReplacedNonCp1252Chars = replacedNonCp1252Chars,
            Skipped = skipped,
            Notes = notes,
        };

    internal static KpWriteResult Fail(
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

/// <summary>WinOLS map pack (.kp) reader and verified format-292 writer.</summary>
public static class KpCodec
{
    /// <summary>Reads a WinOLS .kp file into a format-neutral <see cref="MapPack"/>.</summary>
    public static ReadResult Read(ReadOnlySpan<byte> kpBytes, int? binLength = null, ReadOnlySpan<byte> binBytes = default)
    {
        if (binLength is < 0)
            return ReadResult.Fail($"Invalid BIN length ({binLength.Value}).");

        if (!binBytes.IsEmpty)
        {
            if (binLength is int expectedLen && expectedLen != binBytes.Length)
                return ReadResult.Fail($"BIN length ({binBytes.Length}) does not match expected length ({expectedLen}).");
            binLength = binBytes.Length;
        }

        if (!KpContainer.TryReadHeaderVersion(kpBytes, out uint version, out string? error))
            return ReadResult.Fail(error!);

        if (version == KpContainer.Version292)
            return Kp292Reader.Read(kpBytes, binLength, binBytes);

        return KpBinaryReader.Read(kpBytes, version, binLength, binBytes);
    }

    /// <summary>
    /// Writes a WinOLS format-292 .kp file and reads it back to verify every map (and every BIN cell when
    /// <see cref="KpWriteOptions.VerifyBin"/> is supplied) before returning.
    /// </summary>
    public static KpWriteResult Write292(MapPack pack, KpWriteOptions options) =>
        Kp292Writer.WriteVerified(pack, options);
}
