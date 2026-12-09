using MapPackCore.Xdf;

namespace MapPackCore;

/// <summary>Options controlling TunerPro XDF 1.80 generation.</summary>
public sealed record XdfWriteOptions
{
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public uint? BinSize { get; init; }
    public int MaxBytes { get; init; } = Constants.MaxXdfBytes;

    /// <summary>Optional BIN image used to verify BIN-backed axes before emitting them as internal pure axes.</summary>
    public ReadOnlyMemory<byte>? VerifyBin { get; init; }
}

/// <summary>TunerPro XDF 1.80 reader and writer.</summary>
public static class XdfCodec
{
    /// <summary>Reads a TunerPro XDF file into a format-neutral <see cref="MapPack"/>.</summary>
    public static ReadResult Read(ReadOnlySpan<byte> xdfBytes, int? binLength = null) =>
        XdfReader.Read(xdfBytes, binLength);

    /// <summary>Serializes a <see cref="MapPack"/> into TunerPro XDF 1.80 XML bytes.</summary>
    public static WriteResult Write(MapPack pack, XdfWriteOptions? options = null) =>
        XdfWriter.Write(pack, options ?? new XdfWriteOptions());
}
