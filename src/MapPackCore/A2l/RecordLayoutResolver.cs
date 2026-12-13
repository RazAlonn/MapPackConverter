namespace MapPackCore.A2l;

/// <summary>Helpers for mapping ASAP2 data types, alignments, RECORD_LAYOUT structures, and BIN layout reads.</summary>
internal static class RecordLayoutResolver
{
    public static uint ByteSize(A2lDataType dtype) => dtype switch
    {
        A2lDataType.UByte or A2lDataType.SByte => 1,
        A2lDataType.UWord or A2lDataType.SWord or A2lDataType.Float16Ieee => 2,
        A2lDataType.ULong or A2lDataType.SLong or A2lDataType.Float32Ieee => 4,
        A2lDataType.AUInt64 or A2lDataType.AInt64 or A2lDataType.Float64Ieee => 8,
        _ => 0,
    };

    public static bool TryToCellType(A2lDataType dtype, bool isBigEndian, out CellType cell, out bool signed)
    {
        switch (dtype)
        {
            case A2lDataType.UByte:
                cell = CellType.U8;
                signed = false;
                return true;
            case A2lDataType.SByte:
                cell = CellType.U8;
                signed = true;
                return true;
            case A2lDataType.UWord:
                cell = isBigEndian ? CellType.U16Hi : CellType.U16Lo;
                signed = false;
                return true;
            case A2lDataType.SWord:
                cell = isBigEndian ? CellType.U16Hi : CellType.U16Lo;
                signed = true;
                return true;
            case A2lDataType.ULong:
                cell = isBigEndian ? CellType.U32Hi : CellType.U32Lo;
                signed = false;
                return true;
            case A2lDataType.SLong:
                cell = isBigEndian ? CellType.U32Hi : CellType.U32Lo;
                signed = true;
                return true;
            case A2lDataType.Float32Ieee:
                cell = isBigEndian ? CellType.F32Hi : CellType.F32Lo;
                signed = true;
                return true;
            default:
                cell = default;
                signed = false;
                return false;
        }
    }

    public static A2lAlignment EffectiveAlignment(A2lDocument doc, A2lRecordLayout layout) =>
        layout.AlignmentOverride is { } ov ? ov.ApplyTo(doc.Alignment) : doc.Alignment;

    public static bool TryAlign(ulong position, uint alignment, out ulong aligned)
    {
        if (alignment <= 1)
        {
            aligned = position;
            return position <= uint.MaxValue;
        }

        ulong rem = position % alignment;
        if (rem == 0)
        {
            aligned = position;
            return position <= uint.MaxValue;
        }

        ulong add = alignment - rem;
        if (position > uint.MaxValue - add)
        {
            aligned = 0;
            return false;
        }

        aligned = position + add;
        return true;
    }

    public static bool TryAlignFor(ulong position, A2lDataType dtype, A2lAlignment alignment, out ulong aligned) =>
        TryAlign(position, alignment.Of(dtype), out aligned);

    public static bool TryAdvance(ulong position, A2lDataType dtype, uint count, out ulong nextPosition)
    {
        uint elemSize = ByteSize(dtype);
        if (elemSize == 0)
        {
            nextPosition = 0;
            return false;
        }

        ulong delta = (ulong)count * elemSize;
        if (position > SegmentMapper.AddressSpaceEnd || delta > SegmentMapper.AddressSpaceEnd - position)
        {
            nextPosition = 0;
            return false;
        }

        nextPosition = position + delta;
        return true;
    }

    public static bool TryApplyCalibrationOffset(uint baseAddress, long calibrationOffset, out uint effectiveAddress)
    {
        if (calibrationOffset == 0)
        {
            effectiveAddress = baseAddress;
            return true;
        }

        if (calibrationOffset > 0)
        {
            ulong offset = (ulong)calibrationOffset;
            if (offset > uint.MaxValue - baseAddress)
            {
                effectiveAddress = 0;
                return false;
            }

            effectiveAddress = (uint)(baseAddress + offset);
            return true;
        }

        // Convert negative offset magnitude safely without overflowing on long.MinValue.
        ulong magnitude = unchecked((ulong)(-(calibrationOffset + 1)) + 1UL);
        if (magnitude > baseAddress)
        {
            effectiveAddress = 0;
            return false;
        }

        effectiveAddress = (uint)(baseAddress - magnitude);
        return true;
    }

    public static bool TryReadAxisCount(
        ReadOnlySpan<byte> binBytes,
        SegmentMapper mapper,
        uint ecuAddress,
        A2lDataType dtype,
        bool isBigEndian,
        out uint count,
        out string? error)
    {
        count = 0;
        error = null;

        if (!TryToCellType(dtype, isBigEndian, out CellType cell, out bool signed) || cell.IsFloat())
        {
            error = $"unsupported NO_AXIS_PTS data type {dtype}";
            return false;
        }

        if (!mapper.TryMapRange(ecuAddress, (uint)cell.ByteSize(), out int binOffset, out error))
            return false;

        if (!cell.TryReadRaw(binBytes, binOffset, signed, out double raw) || !double.IsFinite(raw) || raw < 0 || raw > uint.MaxValue)
        {
            error = $"invalid point count {raw}";
            return false;
        }

        count = (uint)raw;
        return true;
    }

    public static bool TryReadCells(
        ReadOnlySpan<byte> binBytes,
        SegmentMapper mapper,
        uint ecuAddress,
        CellType cell,
        bool signed,
        uint count,
        out int binOffset,
        out double[]? values,
        out string? error)
    {
        binOffset = 0;
        values = null;
        error = null;

        ulong totalBytes64 = (ulong)count * (ulong)cell.ByteSize();
        if (totalBytes64 > uint.MaxValue)
        {
            error = $"{count} values at 0x{ecuAddress:X} run past the end of the BIN";
            return false;
        }

        if (!mapper.TryMapRange(ecuAddress, (uint)totalBytes64, out binOffset, out error))
            return false;

        int step = cell.ByteSize();
        var result = new double[count];
        for (int i = 0; i < result.Length; i++)
        {
            if (!cell.TryReadRaw(binBytes, binOffset + i * step, signed, out double raw))
            {
                error = $"value at 0x{ecuAddress + (uint)(i * step):X} runs past the end of the BIN";
                return false;
            }

            result[i] = raw;
        }

        values = result;
        return true;
    }

    public static A2lLayoutItem? FindAxisItem(A2lRecordLayout layout, A2lLayoutItemKind kind, A2lLayoutAxis axis)
    {
        foreach (A2lLayoutItem item in layout.Items)
        {
            if (item.Kind == kind && item.Axis == axis)
                return item;
        }

        return null;
    }

    public static uint? GetFixedAxisCount(A2lRecordLayout layout, A2lLayoutAxis axis) =>
        layout.FixNoAxisPts.TryGetValue(axis, out uint count) ? count : null;
}
