namespace MapPackCore.A2l;

/// <summary>Helpers for mapping ASAP2 data types, alignments, and RECORD_LAYOUT structures.</summary>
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

    public static A2lLayoutItem? FindFncValues(A2lRecordLayout layout)
    {
        foreach (A2lLayoutItem item in layout.Items)
        {
            if (item.Kind == A2lLayoutItemKind.FncValues)
                return item;
        }

        return null;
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
