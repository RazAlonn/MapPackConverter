using MapPackCore.A2l;

namespace MapPackCore;

/// <summary>How strictly the accompanying BIN must match the A2L's flash span and EPK identity.</summary>
public enum A2lBinMatch
{
    /// <summary>BIN length must equal the A2L flash span and contain the A2L's EPK at ADDR_EPK.</summary>
    Strict,

    /// <summary>Do not fail on BIN length or EPK mismatch; map addresses and skip out-of-range items.</summary>
    Relaxed,
}

/// <summary>Options controlling ASAM A2L reading and BIN address mapping.</summary>
public sealed record A2lOptions(
    A2lBinMatch BinMatch = A2lBinMatch.Strict,
    uint? ManualRomBaseOverride = null,
    bool IncludeNonCalibrationFlash = false);

/// <summary>Memory layout and identity metadata extracted from an A2L module.</summary>
public sealed record A2lLayoutInfo(
    uint RomBase,
    ulong RomEnd,
    IReadOnlyList<(uint Start, ulong End)> CalibrationSegments,
    uint? EpkAddress,
    string Epk,
    bool IsBigEndian);

/// <summary>Result of reading an ASAM A2L + BIN pair into a format-neutral <see cref="MapPack"/>.</summary>
public sealed record A2lReadResult
{
    public bool IsSuccess => Error is null && Pack is not null;
    public string? Error { get; init; }
    public MapPack? Pack { get; init; }
    public A2lLayoutInfo? Layout { get; init; }
    public int InlineAxes { get; init; }
    public int SharedAxes { get; init; }
    public int LabelAxes { get; init; }
    public int IndexAxes { get; init; }
    public IReadOnlyDictionary<string, int> LabelAxisReasons { get; init; } = new Dictionary<string, int>();
    public int RawShownCount { get; init; }
    public int AsciiSkippedCount { get; init; }
    public IReadOnlyList<SkippedItem> Skipped => Pack?.Skipped ?? [];
    public IReadOnlyList<string> Notes => Pack?.Notes ?? [];

    public ReadResult ToReadResult() => IsSuccess ? ReadResult.Ok(Pack!) : ReadResult.Fail(Error!);

    internal static A2lReadResult Ok(
        MapPack pack,
        A2lLayoutInfo layout,
        int inlineAxes,
        int sharedAxes,
        int labelAxes,
        int indexAxes,
        IReadOnlyDictionary<string, int> labelAxisReasons,
        int rawShownCount,
        int asciiSkippedCount) =>
        new()
        {
            Pack = pack,
            Layout = layout,
            InlineAxes = inlineAxes,
            SharedAxes = sharedAxes,
            LabelAxes = labelAxes,
            IndexAxes = indexAxes,
            LabelAxisReasons = labelAxisReasons,
            RawShownCount = rawShownCount,
            AsciiSkippedCount = asciiSkippedCount,
        };

    internal static A2lReadResult Fail(string error) => new() { Error = error };
}

/// <summary>ASAM MCD-2 MC (A2L) reader producing a format-neutral <see cref="MapPack"/> against an ECU BIN.</summary>
public static class A2lReader
{
    /// <summary>
    /// Parses an A2L file, validates its memory segments and EPK against <paramref name="binBytes"/>,
    /// and resolves all supported characteristics and axes into a <see cref="MapPack"/>.
    /// </summary>
    public static A2lReadResult Read(
        ReadOnlySpan<byte> a2lBytes,
        ReadOnlySpan<byte> binBytes,
        A2lOptions? options = null)
    {
        if (a2lBytes.IsEmpty)
            return A2lReadResult.Fail("A2L input is empty.");

        if (binBytes.IsEmpty)
            return A2lReadResult.Fail("BIN input is empty.");

        A2lOptions effectiveOptions = options ?? new A2lOptions();

        A2lParseResult parsed = A2lParser.Parse(a2lBytes);
        if (!parsed.IsSuccess || parsed.Document is null)
            return A2lReadResult.Fail(parsed.Error ?? "Failed to parse A2L.");

        A2lDocument doc = parsed.Document;

        if (!SegmentMapper.TryBuild(doc, binBytes, effectiveOptions, out SegmentMapper? mapper, out string? layoutError))
            return A2lReadResult.Fail(layoutError!);

        A2lResolutionOutput resolved = RecordResolver.ResolveAll(doc, binBytes, mapper!);

        var notes = new List<string>();
        if (resolved.RawShownCount > 0)
            notes.Add($"{resolved.RawShownCount} map(s) have non-linear, table, or text conversions and are shown as raw values.");
        if (resolved.SharedAxes > 0)
            notes.Add($"{resolved.SharedAxes} axis reference(s) point to shared AXIS_PTS tables in the BIN.");
        if (resolved.LabelAxisReasons.TryGetValue(RecordResolver.DifferenceAxisReason, out int diffAxes) && diffAxes > 0)
        {
            notes.Add(diffAxes == 1
                ? "1 difference-encoded axis decoded to fixed breakpoints."
                : $"{diffAxes} difference-encoded axes decoded to fixed breakpoints.");
        }

        var otherItems = new Dictionary<string, int>(StringComparer.Ordinal);
        if (resolved.AsciiSkippedCount > 0)
            otherItems["ASCII"] = resolved.AsciiSkippedCount;

        var pack = new MapPack
        {
            SourceFormat = MapFormat.A2l,
            FormatDetail = $"ASAM A2L ({(doc.IsBigEndian ? "MSB_FIRST" : "MSB_LAST")})",
            BinSize = (uint)binBytes.Length,
            Maps = resolved.Maps,
            Skipped = resolved.Skipped,
            Notes = notes,
            TotalItemsSeen = doc.Characteristics.Count,
            OtherItems = otherItems,
        };

        return A2lReadResult.Ok(
            pack,
            mapper!.Layout,
            resolved.InlineAxes,
            resolved.SharedAxes,
            resolved.LabelAxes,
            resolved.IndexAxes,
            resolved.LabelAxisReasons,
            resolved.RawShownCount,
            resolved.AsciiSkippedCount);
    }
}
