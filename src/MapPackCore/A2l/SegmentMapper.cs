using MapPackCore.Xdf;

namespace MapPackCore.A2l;

/// <summary>
/// Maps ECU memory addresses from an A2L's FLASH/EPROM/ROM segments to BIN file offsets,
/// enforces strict BIN span and EPK identity verification when requested, and checks
/// calibration-segment membership (supporting single and multi-segment ECUs).
/// </summary>
internal sealed class SegmentMapper
{
    public const ulong AddressSpaceEnd = 0x1_0000_0000UL;

    private readonly IReadOnlyList<(uint Start, ulong End)> _romSegments;
    private readonly IReadOnlyList<(uint Start, ulong End)> _calibrationSegments;
    private readonly int _binLength;
    private readonly bool _includeNonCalibrationFlash;

    private SegmentMapper(
        uint romBase,
        ulong romEnd,
        IReadOnlyList<(uint Start, ulong End)> romSegments,
        IReadOnlyList<(uint Start, ulong End)> calibrationSegments,
        IReadOnlyList<(uint Start, ulong End)> layoutCalibrationSegments,
        uint? epkAddress,
        string epk,
        bool isBigEndian,
        int binLength,
        bool includeNonCalibrationFlash)
    {
        RomBase = romBase;
        RomEnd = romEnd;
        _romSegments = romSegments;
        _calibrationSegments = calibrationSegments;
        _binLength = binLength;
        _includeNonCalibrationFlash = includeNonCalibrationFlash;
        Layout = new A2lLayoutInfo(romBase, romEnd, layoutCalibrationSegments, epkAddress, epk, isBigEndian);
    }

    public uint RomBase { get; }
    public ulong RomEnd { get; }
    public A2lLayoutInfo Layout { get; }

    public static bool TryBuild(
        A2lDocument doc,
        ReadOnlySpan<byte> binBytes,
        A2lOptions options,
        out SegmentMapper? mapper,
        out string? error)
    {
        mapper = null;
        error = null;

        bool strict = options.BinMatch == A2lBinMatch.Strict;

        var selected = CollectRomSegments(doc.Segments);

        if (selected.Count == 0)
        {
            if (!strict && options.ManualRomBaseOverride is uint manualBase)
            {
                ulong end64 = (ulong)manualBase + (ulong)binBytes.Length;
                ulong manualEnd = end64 <= AddressSpaceEnd ? end64 : AddressSpaceEnd;
                (uint Start, ulong End)[] fullRange = [(manualBase, manualEnd)];
                mapper = new SegmentMapper(
                    manualBase,
                    manualEnd,
                    fullRange,
                    fullRange,
                    fullRange,
                    doc.EpkAddress,
                    doc.Epk ?? string.Empty,
                    doc.IsBigEndian,
                    binBytes.Length,
                    options.IncludeNonCalibrationFlash);
                return true;
            }

            error = "The A2L names no FLASH (or EPROM/ROM) memory segment.";
            return false;
        }

        selected.Sort(static (a, b) => a.Address.CompareTo(b.Address));

        uint flashBase = selected[0].Address;
        ulong flashEnd = flashBase;
        var romRanges = new List<(uint Start, ulong End)>(selected.Count);
        var calRanges = new List<(uint Start, ulong End)>();

        foreach (A2lMemorySegment seg in selected)
        {
            ulong segEnd64 = (ulong)seg.Address + seg.Size;
            if (segEnd64 > AddressSpaceEnd)
            {
                error = $"Memory segment {seg.Name} (0x{seg.Address:X} + 0x{seg.Size:X}) exceeds the 32-bit address space.";
                return false;
            }

            if (seg.Address < flashEnd)
            {
                error = $"FLASH/ROM memory segments overlap at {seg.Name} (0x{seg.Address:X}).";
                return false;
            }

            flashEnd = segEnd64;
            romRanges.Add((seg.Address, segEnd64));

            if (IsCalibrationPrgType(seg.PrgType))
                calRanges.Add((seg.Address, segEnd64));
        }

        if (calRanges.Count == 0 && !options.IncludeNonCalibrationFlash)
        {
            error = "The A2L names no DATA FLASH calibration segment.";
            return false;
        }

        uint effectiveBase = options.ManualRomBaseOverride ?? flashBase;
        ulong effectiveEnd;
        if (options.ManualRomBaseOverride is uint ov)
        {
            ulong ovEnd64 = (ulong)ov + (ulong)binBytes.Length;
            effectiveEnd = ovEnd64 <= AddressSpaceEnd ? ovEnd64 : AddressSpaceEnd;
        }
        else
        {
            effectiveEnd = flashEnd;
        }

        if (strict)
        {
            if (options.ManualRomBaseOverride is null)
            {
                ulong span = flashEnd - flashBase;
                if ((ulong)binBytes.Length != span)
                {
                    error =
                        $"The BIN is {binBytes.Length} bytes, but the A2L's flash runs from 0x{flashBase:X} to 0x{flashEnd:X} ({span} bytes): not the BIN for this A2L, or not a full flash read.";
                    return false;
                }
            }
            else
            {
                if (effectiveBase > flashEnd)
                {
                    error = $"Manual ROM base 0x{effectiveBase:X} lies past the A2L's flash end 0x{flashEnd:X}.";
                    return false;
                }

                ulong span = flashEnd - effectiveBase;
                if ((ulong)binBytes.Length != span)
                {
                    error =
                        $"The BIN is {binBytes.Length} bytes, but the span from manual base 0x{effectiveBase:X} to 0x{flashEnd:X} is {span} bytes.";
                    return false;
                }
            }

            if (doc.EpkAddress is not uint epkAddr)
            {
                error = "The A2L gives no ADDR_EPK, so the BIN cannot be verified against it.";
                return false;
            }

            if (doc.Epk is null)
            {
                error = "The A2L gives no EPK, so the BIN cannot be verified against it.";
                return false;
            }

            if (doc.Epk.Length == 0)
            {
                error = "The A2L's EPK is empty, so the BIN cannot be verified against it.";
                return false;
            }

            if (epkAddr < effectiveBase)
            {
                error = $"ADDR_EPK 0x{epkAddr:X} lies below the ROM base 0x{effectiveBase:X}.";
                return false;
            }

            ulong epkOff64 = epkAddr - effectiveBase;
            if (epkOff64 > (ulong)binBytes.Length || !MatchesCp1252Epk(binBytes, (int)epkOff64, doc.Epk))
            {
                error = $"The BIN does not hold the A2L's identity text \"{doc.Epk}\" at 0x{epkAddr:X}: wrong BIN for this A2L.";
                return false;
            }
        }

        mapper = new SegmentMapper(
            effectiveBase,
            effectiveEnd,
            CoalesceRanges(romRanges),
            CoalesceRanges(calRanges),
            calRanges,
            doc.EpkAddress,
            doc.Epk ?? string.Empty,
            doc.IsBigEndian,
            binBytes.Length,
            options.IncludeNonCalibrationFlash);
        return true;
    }

    public bool TryMapRange(uint ecuAddress, uint byteLength, out int binOffset, out string? error)
    {
        binOffset = 0;
        error = null;

        if (ecuAddress < RomBase)
        {
            error = $"address 0x{ecuAddress:X} is below ROM base 0x{RomBase:X}";
            return false;
        }

        if ((ulong)ecuAddress + byteLength > AddressSpaceEnd)
        {
            error = $"{byteLength} bytes at 0x{ecuAddress:X} exceed the 32-bit address space";
            return false;
        }

        ulong start = ecuAddress - RomBase;
        ulong end = start + byteLength;
        if (start > int.MaxValue || end > (ulong)_binLength)
        {
            error = byteLength == 0
                ? $"address 0x{ecuAddress:X} is past the end of the BIN"
                : $"{byteLength} bytes at 0x{ecuAddress:X} run past the end of the BIN";
            return false;
        }

        binOffset = (int)start;
        return true;
    }

    public bool IsInAllowedArea(uint startAddress, ulong endAddressExclusive)
    {
        if (endAddressExclusive < startAddress)
            return false;

        IReadOnlyList<(uint Start, ulong End)> allowed = _includeNonCalibrationFlash
            ? _romSegments
            : _calibrationSegments;

        for (int i = 0; i < allowed.Count; i++)
        {
            var (segStart, segEnd) = allowed[i];
            if (startAddress >= segStart && endAddressExclusive <= segEnd)
                return true;
        }

        return false;
    }

    private static bool IsCalibrationPrgType(string prgType) =>
        prgType.Equals("DATA", StringComparison.OrdinalIgnoreCase)
        || prgType.Equals("CALIBRATION_VARIABLES", StringComparison.OrdinalIgnoreCase);

    private static bool IsExcludedFromFlash(A2lMemorySegment seg) =>
        seg.Size == 0
        || seg.PrgType.Equals("EXCLUDE_FROM_FLASH", StringComparison.OrdinalIgnoreCase);

    private static List<(uint Start, ulong End)> CoalesceRanges(List<(uint Start, ulong End)> sorted)
    {
        if (sorted.Count <= 1)
            return sorted;

        var merged = new List<(uint Start, ulong End)>(sorted.Count) { sorted[0] };
        for (int i = 1; i < sorted.Count; i++)
        {
            (uint Start, ulong End) prev = merged[^1];
            (uint Start, ulong End) cur = sorted[i];
            if (cur.Start == prev.End)
                merged[^1] = (prev.Start, cur.End);
            else
                merged.Add(cur);
        }

        return merged;
    }

    private static List<A2lMemorySegment> CollectRomSegments(IReadOnlyList<A2lMemorySegment> segments)
    {
        var flash = new List<A2lMemorySegment>();
        for (int i = 0; i < segments.Count; i++)
        {
            A2lMemorySegment seg = segments[i];
            if (!IsExcludedFromFlash(seg)
                && seg.MemoryType.Equals("FLASH", StringComparison.OrdinalIgnoreCase))
            {
                flash.Add(seg);
            }
        }

        if (flash.Count > 0)
            return flash;

        // Multi-ECU support: older Bosch ECUs (e.g. MED9.1, ME7) declare non-volatile segments as EPROM or ROM.
        var rom = new List<A2lMemorySegment>();
        for (int i = 0; i < segments.Count; i++)
        {
            A2lMemorySegment seg = segments[i];
            if (IsExcludedFromFlash(seg))
                continue;

            string mem = seg.MemoryType;
            if (mem.Equals("EPROM", StringComparison.OrdinalIgnoreCase)
                || mem.Equals("ROM", StringComparison.OrdinalIgnoreCase))
            {
                rom.Add(seg);
            }
        }

        return rom;
    }

    private static bool MatchesCp1252Epk(ReadOnlySpan<byte> bin, int offset, string epk)
    {
        if (offset < 0 || !TextEncoding.TryEncodeCp1252(epk, out byte[] expected))
            return false;

        if (expected.Length > bin.Length - offset)
            return false;

        return bin.Slice(offset, expected.Length).SequenceEqual(expected);
    }
}
