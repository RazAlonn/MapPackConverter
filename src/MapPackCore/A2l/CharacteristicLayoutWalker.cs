namespace MapPackCore.A2l;

internal sealed record CharacteristicLayoutResult(
    uint ValuesEcuAddr,
    int ValuesBinOffset,
    CellType ValuesCell,
    bool ValuesSigned,
    uint Cols,
    uint Rows,
    bool ColumnDir,
    A2lInlineAxisData?[] InlineRaw,
    (uint Start, ulong End)?[] InlineCountRanges);

/// <summary>Walks a CHARACTERISTIC's RECORD_LAYOUT items against the BIN to locate values and inline axes.</summary>
internal static class CharacteristicLayoutWalker
{
    public static bool TryWalk(
        A2lDocument doc,
        ReadOnlySpan<byte> binBytes,
        SegmentMapper mapper,
        IReadOnlyDictionary<string, A2lResolvedAxisTable> axisTables,
        A2lCharacteristic ch,
        A2lRecordLayout layout,
        out CharacteristicLayoutResult? result,
        out string? error)
    {
        result = null;
        error = null;

        if (!RecordLayoutResolver.TryApplyCalibrationOffset(ch.Address, doc.EcuCalibrationOffset, out uint startAddress))
        {
            error = "not resolved: address overflow after applying ECU_CALIBRATION_OFFSET";
            return false;
        }

        ulong position = startAddress;
        A2lAlignment alignment = RecordLayoutResolver.EffectiveAlignment(doc, layout);
        bool charBigEndian = ch.ByteOrderBigEndian ?? doc.IsBigEndian;
        bool staticOffsets = layout.StaticRecordLayout || layout.StaticAddressOffsets;

        uint?[] counts = [null, null];
        A2lInlineAxisData?[] inlineRaw = [null, null];
        (uint Start, ulong End)?[] inlineCountRanges = [null, null];

        bool hasValues = false;
        uint valuesEcuAddr = 0;
        int valuesBinOffset = 0;
        CellType valuesCell = default;
        bool valuesSigned = false;
        uint cols = 0;
        uint rows = 0;
        bool columnDir = false;

        for (int i = 0; i < layout.Items.Count; i++)
        {
            A2lLayoutItem item = layout.Items[i];
            // Element 0 starts at the declared ECU address; alignment padding applies only between items.
            if (i > 0 && !RecordLayoutResolver.TryAlignFor(position, item.DataType, alignment, out position))
            {
                error = "not resolved: address overflow during layout alignment";
                return false;
            }

            if (position > uint.MaxValue)
            {
                error = "not resolved: address overflow";
                return false;
            }

            uint itemAddress = (uint)position;

            switch (item.Kind)
            {
                case A2lLayoutItemKind.NoAxisPts:
                    if (!TryWalkNoAxisPts(item, ch, binBytes, mapper, charBigEndian, counts, inlineCountRanges, itemAddress, ref position, out error))
                        return false;
                    break;

                case A2lLayoutItemKind.AxisPts:
                    if (!TryWalkInlineAxisPts(item, layout, ch, binBytes, mapper, charBigEndian, staticOffsets, counts, inlineRaw, itemAddress, ref position, out error))
                        return false;
                    break;

                case A2lLayoutItemKind.FncValues:
                    if (hasValues)
                    {
                        error = "not resolved: layout gives the values twice";
                        return false;
                    }

                    if (!TryWalkFncValues(
                        item,
                        layout,
                        ch,
                        mapper,
                        axisTables,
                        charBigEndian,
                        staticOffsets,
                        counts,
                        itemAddress,
                        ref position,
                        out valuesBinOffset,
                        out valuesCell,
                        out valuesSigned,
                        out cols,
                        out rows,
                        out columnDir,
                        out error))
                    {
                        return false;
                    }

                    valuesEcuAddr = itemAddress;
                    hasValues = true;
                    break;

                case A2lLayoutItemKind.Reserved:
                    if (!RecordLayoutResolver.TryAdvance(position, item.DataType, 1, out position))
                    {
                        error = "not resolved: address overflow";
                        return false;
                    }

                    break;

                default:
                    error = $"not resolved: unsupported record layout item {item.Kind}";
                    return false;
            }
        }

        if (!hasValues)
        {
            error = $"not resolved: layout {layout.Name} has no FNC_VALUES";
            return false;
        }

        result = new CharacteristicLayoutResult(
            valuesEcuAddr,
            valuesBinOffset,
            valuesCell,
            valuesSigned,
            cols,
            rows,
            columnDir,
            inlineRaw,
            inlineCountRanges);
        return true;
    }

    private static bool TryWalkNoAxisPts(
        A2lLayoutItem item,
        A2lCharacteristic ch,
        ReadOnlySpan<byte> binBytes,
        SegmentMapper mapper,
        bool charBigEndian,
        uint?[] counts,
        (uint Start, ulong End)?[] inlineCountRanges,
        uint itemAddress,
        ref ulong position,
        out string? error)
    {
        error = null;
        if (!TryAxisIndex(item.Axis, out int axIdx))
        {
            error = $"not resolved: layout counts unsupported axis {item.Axis}";
            return false;
        }

        if (axIdx >= ch.Axes.Count)
        {
            error = $"not resolved: layout counts axis {axIdx} that the object lacks";
            return false;
        }

        A2lAxisDescr axDescr = ch.Axes[axIdx];
        if (axDescr.Attr != A2lAxisAttr.StdAxis)
        {
            error = $"not resolved: layout counts axis {axIdx}, which is not STD_AXIS";
            return false;
        }

        if (counts[axIdx].HasValue)
        {
            error = $"not resolved: layout counts axis {axIdx} twice";
            return false;
        }

        bool axBigEndian = axDescr.ByteOrderBigEndian ?? charBigEndian;
        if (!RecordLayoutResolver.TryReadAxisCount(binBytes, mapper, itemAddress, item.DataType, axBigEndian, out uint readCount, out string? readErr))
        {
            error = $"not resolved: {readErr}";
            return false;
        }

        if (readCount == 0 || readCount > axDescr.MaxAxisPoints)
        {
            error = $"not resolved: {readCount} points in the BIN on axis {axIdx}, A2L allows 1 to {axDescr.MaxAxisPoints}";
            return false;
        }

        counts[axIdx] = readCount;
        inlineCountRanges[axIdx] = (itemAddress, itemAddress + (ulong)RecordLayoutResolver.ByteSize(item.DataType));
        if (!RecordLayoutResolver.TryAdvance(position, item.DataType, 1, out position))
        {
            error = "not resolved: address overflow";
            return false;
        }

        return true;
    }

    private static bool TryWalkInlineAxisPts(
        A2lLayoutItem item,
        A2lRecordLayout layout,
        A2lCharacteristic ch,
        ReadOnlySpan<byte> binBytes,
        SegmentMapper mapper,
        bool charBigEndian,
        bool staticOffsets,
        uint?[] counts,
        A2lInlineAxisData?[] inlineRaw,
        uint itemAddress,
        ref ulong position,
        out string? error)
    {
        error = null;
        if (!TryAxisIndex(item.Axis, out int axIdx))
        {
            error = $"not resolved: layout gives unsupported axis {item.Axis}";
            return false;
        }

        if (!string.Equals(item.Addressing, "DIRECT", StringComparison.OrdinalIgnoreCase))
        {
            error = $"not resolved: axis {axIdx} uses unsupported addressing {item.Addressing}";
            return false;
        }

        if (inlineRaw[axIdx].HasValue)
        {
            error = $"not resolved: layout gives axis {axIdx} points twice";
            return false;
        }

        if (axIdx >= ch.Axes.Count || ch.Axes[axIdx].Attr != A2lAxisAttr.StdAxis)
        {
            error = $"not resolved: axis {axIdx}: STD_AXIS and inline points in the layout do not match";
            return false;
        }

        if (!A2lAxisResolver.TryResolveStdAxisCount(
            layout,
            axIdx,
            ch.Axes[axIdx],
            counts,
            $"not resolved: axis {axIdx} points come before their count",
            out uint axCount,
            out error))
        {
            return false;
        }

        bool axBigEndian = ch.Axes[axIdx].ByteOrderBigEndian ?? charBigEndian;
        if (!RecordLayoutResolver.TryToCellType(item.DataType, axBigEndian, out CellType axCell, out bool axSigned))
        {
            error = $"not resolved: axis {axIdx} has unsupported data type {item.DataType}";
            return false;
        }

        if (!RecordLayoutResolver.TryReadCells(binBytes, mapper, itemAddress, axCell, axSigned, axCount, out int axBinOff, out double[]? axRaw, out string? axErr))
        {
            error = $"not resolved: {axErr}";
            return false;
        }

        inlineRaw[axIdx] = new A2lInlineAxisData(itemAddress, axBinOff, axCell, axSigned, item.IndexMode == A2lIndexMode.IndexDecr, axRaw!);
        uint advanceCount = staticOffsets ? Math.Max(axCount, ch.Axes[axIdx].MaxAxisPoints) : axCount;
        if (!RecordLayoutResolver.TryAdvance(position, item.DataType, advanceCount, out position))
        {
            error = "not resolved: address overflow";
            return false;
        }

        return true;
    }

    private static bool TryWalkFncValues(
        A2lLayoutItem item,
        A2lRecordLayout layout,
        A2lCharacteristic ch,
        SegmentMapper mapper,
        IReadOnlyDictionary<string, A2lResolvedAxisTable> axisTables,
        bool charBigEndian,
        bool staticOffsets,
        uint?[] counts,
        uint itemAddress,
        ref ulong position,
        out int valuesBinOffset,
        out CellType valuesCell,
        out bool valuesSigned,
        out uint cols,
        out uint rows,
        out bool columnDir,
        out string? error)
    {
        valuesBinOffset = 0;
        valuesCell = default;
        valuesSigned = false;
        cols = 0;
        rows = 0;
        columnDir = false;
        error = null;

        if (!string.Equals(item.Addressing, "DIRECT", StringComparison.OrdinalIgnoreCase))
        {
            error = $"not resolved: unsupported FNC_VALUES addressing {item.Addressing}";
            return false;
        }

        if (item.IndexMode is not (A2lIndexMode.RowDir or A2lIndexMode.ColumnDir))
        {
            error = $"not resolved: unsupported FNC_VALUES index mode {item.IndexMode}";
            return false;
        }

        if (!TryResolveFncDimensions(layout, ch, axisTables, counts, out cols, out rows, out uint maxCols, out uint maxRows, out error))
            return false;

        bool isColumnDir = item.IndexMode == A2lIndexMode.ColumnDir;
        if (ch.Kind == A2lCharKind.Map && layout.StaticRecordLayout)
        {
            // Under STATIC_RECORD_LAYOUT, each 2D row/column is padded to MaxAxisPoints;
            // skip strided tables instead of reading unused padding slots as active cells.
            if (!isColumnDir && rows > 1 && cols < maxCols)
            {
                error = $"not resolved: STATIC_RECORD_LAYOUT 2D map has strided rows ({cols} active of {maxCols} max columns)";
                return false;
            }

            if (isColumnDir && cols > 1 && rows < maxRows)
            {
                error = $"not resolved: STATIC_RECORD_LAYOUT 2D map has strided columns ({rows} active of {maxRows} max rows)";
                return false;
            }
        }

        if (!RecordLayoutResolver.TryToCellType(item.DataType, charBigEndian, out valuesCell, out valuesSigned))
        {
            error = $"not resolved: unsupported data type {item.DataType}";
            return false;
        }

        ulong totalCells = (ulong)cols * rows;
        ulong totalBytes64 = totalCells * (ulong)valuesCell.ByteSize();
        if (totalCells > uint.MaxValue || totalBytes64 > uint.MaxValue)
        {
            error = "not resolved: size overflow";
            return false;
        }

        if (!mapper.TryMapRange(itemAddress, (uint)totalBytes64, out valuesBinOffset, out string? valRangeErr))
        {
            error = $"not resolved: {valRangeErr}";
            return false;
        }

        columnDir = isColumnDir;

        ulong advanceCells = staticOffsets ? (ulong)maxCols * maxRows : totalCells;
        if (advanceCells > uint.MaxValue)
        {
            error = "not resolved: size overflow";
            return false;
        }

        if (!RecordLayoutResolver.TryAdvance(position, item.DataType, (uint)advanceCells, out position))
        {
            error = "not resolved: address overflow";
            return false;
        }

        return true;
    }

    private static bool TryResolveFncDimensions(
        A2lRecordLayout layout,
        A2lCharacteristic ch,
        IReadOnlyDictionary<string, A2lResolvedAxisTable> axisTables,
        uint?[] counts,
        out uint cols,
        out uint rows,
        out uint maxCols,
        out uint maxRows,
        out string? error)
    {
        cols = 0;
        rows = 0;
        maxCols = 1;
        maxRows = 1;
        error = null;

        uint nx = 1;
        uint ny = 1;
        uint maxNx = 1;
        uint maxNy = 1;

        for (int a = 0; a < ch.Axes.Count; a++)
        {
            A2lAxisDescr axDescr = ch.Axes[a];
            uint cCount;
            uint cMax;
            switch (axDescr.Attr)
            {
                case A2lAxisAttr.StdAxis:
                    if (!A2lAxisResolver.TryResolveStdAxisCount(
                        layout,
                        a,
                        axDescr,
                        counts,
                        $"not resolved: STD_AXIS {a} has no count before the values",
                        out cCount,
                        out error))
                    {
                        return false;
                    }

                    cMax = Math.Max(cCount, axDescr.MaxAxisPoints);
                    break;

                case A2lAxisAttr.ComAxis:
                    if (string.IsNullOrEmpty(axDescr.AxisPtsRef))
                    {
                        error = "not resolved: COM_AXIS without a reference";
                        return false;
                    }

                    if (!axisTables.TryGetValue(axDescr.AxisPtsRef, out A2lResolvedAxisTable? tbl))
                    {
                        error = $"not resolved: axis table {axDescr.AxisPtsRef} not resolved";
                        return false;
                    }

                    cCount = tbl.Count;
                    cMax = Math.Max(cCount, tbl.MaxAxisPoints);
                    break;

                case A2lAxisAttr.FixAxis:
                    if (!A2lAxisResolver.TryGetFixAxisCount(axDescr.FixAxis, out cCount, out string? fixErr))
                    {
                        error = $"not resolved: {fixErr}";
                        return false;
                    }

                    cMax = cCount;
                    break;

                default:
                    error = $"not resolved: unsupported axis attribute {axDescr.Attr}";
                    return false;
            }

            if (a == 0)
            {
                nx = cCount;
                maxNx = cMax;
            }
            else
            {
                ny = cCount;
                maxNy = cMax;
            }
        }

        switch (ch.Kind)
        {
            case A2lCharKind.Value:
                cols = 1;
                rows = 1;
                maxCols = 1;
                maxRows = 1;
                break;

            case A2lCharKind.ValBlk:
                if (!TryBlockDimensions(ch, out cols, out rows, out string? blkErr))
                {
                    error = $"not resolved: {blkErr}";
                    return false;
                }

                maxCols = cols;
                maxRows = rows;
                break;

            case A2lCharKind.Curve:
                cols = nx;
                rows = 1;
                maxCols = maxNx;
                maxRows = 1;
                break;

            case A2lCharKind.Map:
                cols = nx;
                rows = ny;
                maxCols = maxNx;
                maxRows = maxNy;
                break;
        }

        return true;
    }

    private static bool TryBlockDimensions(A2lCharacteristic ch, out uint cols, out uint rows, out string? error)
    {
        cols = 0;
        rows = 0;
        error = null;

        if (ch.MatrixDim is { } dims)
        {
            if (!TryMatrixDimensions(dims, out uint mCols, out uint mRows, out uint mTotal, out error))
                return false;

            if (ch.Number.HasValue && ch.Number.Value != mTotal)
            {
                error = $"NUMBER {ch.Number.Value} and MATRIX_DIM {mTotal} disagree";
                return false;
            }

            cols = mCols;
            rows = mRows;
            return true;
        }

        if (ch.Number.HasValue)
        {
            cols = ch.Number.Value;
            rows = 1;
            return true;
        }

        error = "block without NUMBER or MATRIX_DIM";
        return false;
    }

    private static bool TryMatrixDimensions(
        IReadOnlyList<uint> dims,
        out uint cols,
        out uint rows,
        out uint total,
        out string? error)
    {
        cols = 0;
        rows = 0;
        total = 0;
        error = null;

        int used = 0;
        while (used < dims.Count && dims[used] != 0)
            used++;

        for (int i = used; i < dims.Count; i++)
        {
            if (dims[i] != 0)
            {
                error = "MATRIX_DIM has a 0 before a used dimension";
                return false;
            }
        }

        if (used == 0)
        {
            cols = 0;
            rows = 1;
            total = 0;
            return true;
        }

        // Trailing 1s beyond the second dimension are degenerate (e.g. ASAP2 1.6 "MATRIX_DIM 4 3 1");
        // any size > 1 in dimension 3 or higher is a 3D+ block.
        for (int i = 2; i < used; i++)
        {
            if (dims[i] > 1)
            {
                error = "MATRIX_DIM has more than 2 dimensions";
                return false;
            }
        }

        ulong acc = 1;
        for (int i = 0; i < used; i++)
        {
            acc *= dims[i];
            if (acc > uint.MaxValue)
            {
                error = "matrix size overflow";
                return false;
            }
        }

        cols = dims[0];
        rows = used >= 2 ? dims[1] : 1u;
        total = (uint)acc;
        return true;
    }

    private static bool TryAxisIndex(A2lLayoutAxis axis, out int index)
    {
        switch (axis)
        {
            case A2lLayoutAxis.X:
                index = 0;
                return true;
            case A2lLayoutAxis.Y:
                index = 1;
                return true;
            default:
                index = -1;
                return false;
        }
    }
}
