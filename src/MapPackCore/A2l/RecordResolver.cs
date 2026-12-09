namespace MapPackCore.A2l;

internal sealed record A2lResolutionOutput(
    IReadOnlyList<MapEntry> Maps,
    IReadOnlyList<SkippedItem> Skipped,
    int InlineAxes,
    int SharedAxes,
    int LabelAxes,
    int IndexAxes,
    IReadOnlyDictionary<string, int> LabelAxisReasons,
    int RawShownCount,
    int AsciiSkippedCount);

/// <summary>
/// Walks ASAP2 RECORD_LAYOUT definitions for AXIS_PTS and CHARACTERISTIC blocks against the mapped BIN,
/// producing format-neutral <see cref="MapEntry"/> records, axis breakdown counters, and explicit skip reasons.
/// </summary>
internal static class RecordResolver
{
    public const string FixedAxisReason = "a fixed axis (FIX_AXIS): its points are not stored in the BIN";
    public const string DifferenceAxisReason = "a difference-encoded axis (DEPOSIT DIFFERENCE): decoded to fixed breakpoints";

    private sealed record AxisStorage(
        uint EcuAddress,
        int BinOffset,
        CellType Cell,
        bool Signed,
        ResolvedCompu Compu,
        bool IsReverse,
        string? SharedRef);

    private sealed record ResolvedAxis(
        string InputQuantity,
        string Unit,
        int Decimals,
        string[] Labels,
        double[]? NumericValues,
        AxisStorage? Storage,
        bool IsDifferenceEncoded = false,
        bool IsShownRaw = false,
        ConversionNote? RawNote = null);

    private sealed record ResolvedAxisTable(
        uint Count,
        ResolvedAxis Axis);

    private enum AxisKind : byte
    {
        Inline,
        Shared,
        Label,
        Index,
    }

    public static A2lResolutionOutput ResolveAll(
        A2lDocument doc,
        ReadOnlySpan<byte> binBytes,
        SegmentMapper mapper)
    {
        IReadOnlyDictionary<string, string> folders = FunctionTree.BuildFolderMap(doc);

        var axisTables = new Dictionary<string, ResolvedAxisTable>(doc.AxisPts.Count, StringComparer.Ordinal);
        foreach (A2lAxisPts axisPts in doc.AxisPts.Values)
        {
            if (TryResolveAxisPts(doc, binBytes, mapper, axisPts, out ResolvedAxisTable? table))
                axisTables[axisPts.Name] = table!;
        }

        var maps = new List<MapEntry>(doc.Characteristics.Count);
        var skipped = new List<SkippedItem>();
        var labelReasons = new Dictionary<string, int>(StringComparer.Ordinal);
        int inlineAxes = 0;
        int sharedAxes = 0;
        int labelAxes = 0;
        int indexAxes = 0;
        int rawShownCount = 0;
        int asciiSkippedCount = 0;

        for (int i = 0; i < doc.Characteristics.Count; i++)
        {
            A2lCharacteristic ch = doc.Characteristics[i];

            if (ch.Kind == A2lCharKind.Ascii)
            {
                asciiSkippedCount++;
                skipped.Add(new SkippedItem(i, ch.Name, "text value (ASCII): identification, not a map"));
                continue;
            }

            if (ch.Kind is A2lCharKind.Cuboid or A2lCharKind.Cube4 or A2lCharKind.Cube5)
            {
                skipped.Add(new SkippedItem(i, ch.Name, $"unsupported characteristic kind ({ch.Kind}): more than 2 dimensions"));
                continue;
            }

            if (TryResolveCharacteristic(
                doc,
                binBytes,
                mapper,
                axisTables,
                folders,
                ch,
                maps.Count,
                out MapEntry? entry,
                out bool isShownRaw,
                out (AxisKind Kind, string? LabelReason)? xKind,
                out (AxisKind Kind, string? LabelReason)? yKind,
                out string? reason))
            {
                maps.Add(entry!);
                if (isShownRaw)
                    rawShownCount++;

                CountAxis(xKind, ref inlineAxes, ref sharedAxes, ref labelAxes, ref indexAxes, labelReasons);
                CountAxis(yKind, ref inlineAxes, ref sharedAxes, ref labelAxes, ref indexAxes, labelReasons);
            }
            else
            {
                skipped.Add(new SkippedItem(i, ch.Name, reason!));
            }
        }

        return new A2lResolutionOutput(
            maps,
            skipped,
            inlineAxes,
            sharedAxes,
            labelAxes,
            indexAxes,
            labelReasons,
            rawShownCount,
            asciiSkippedCount);
    }

    private static void CountAxis(
        (AxisKind Kind, string? LabelReason)? info,
        ref int inlineAxes,
        ref int sharedAxes,
        ref int labelAxes,
        ref int indexAxes,
        Dictionary<string, int> labelReasons)
    {
        if (info is not { } v)
            return;

        switch (v.Kind)
        {
            case AxisKind.Inline:
                inlineAxes++;
                break;
            case AxisKind.Shared:
                sharedAxes++;
                break;
            case AxisKind.Index:
                indexAxes++;
                break;
            case AxisKind.Label:
                labelAxes++;
                string key = v.LabelReason ?? "fixed labels";
                labelReasons[key] = labelReasons.TryGetValue(key, out int cur) ? cur + 1 : 1;
                break;
        }
    }

    private static bool TryResolveAxisPts(
        A2lDocument doc,
        ReadOnlySpan<byte> binBytes,
        SegmentMapper mapper,
        A2lAxisPts axis,
        out ResolvedAxisTable? resolved)
    {
        resolved = null;

        if (!TryResolveDepositMode(axis.DepositMode, doc.DefaultDepositMode, out bool isDifference, out _))
            return false;

        if (!doc.RecordLayouts.TryGetValue(axis.Deposit, out A2lRecordLayout? layout))
            return false;

        if (!CompuResolver.TryResolve(doc, axis.Conversion, axis.Format, axis.PhysUnit, out ResolvedCompu? compu, out _))
            return false;

        if (!TryApplyCalibrationOffset(axis.Address, doc.EcuCalibrationOffset, out uint startAddress))
            return false;

        ulong position = startAddress;
        A2lAlignment alignment = RecordLayoutResolver.EffectiveAlignment(doc, layout);
        bool isBigEndian = axis.ByteOrderBigEndian ?? doc.IsBigEndian;
        bool staticOffsets = layout.StaticRecordLayout || layout.StaticAddressOffsets;

        uint count = RecordLayoutResolver.GetFixedAxisCount(layout, A2lLayoutAxis.X) ?? axis.MaxAxisPoints;
        bool counted = false;
        bool hasPoints = false;
        uint pointsEcuAddr = 0;
        int pointsBinOffset = 0;
        CellType pointsCell = default;
        bool pointsSigned = false;
        bool pointsReverse = false;
        double[]? rawPoints = null;

        for (int i = 0; i < layout.Items.Count; i++)
        {
            A2lLayoutItem item = layout.Items[i];
            // Element 0 starts at the declared ECU address; alignment padding applies only between items.
            if (i > 0 && !RecordLayoutResolver.TryAlignFor(position, item.DataType, alignment, out position))
                return false;
            if (position > uint.MaxValue)
                return false;

            uint itemAddress = (uint)position;

            switch (item.Kind)
            {
                case A2lLayoutItemKind.NoAxisPts when item.Axis == A2lLayoutAxis.X:
                    if (counted || hasPoints)
                        return false;
                    counted = true;
                    if (!TryReadAxisCount(binBytes, mapper, itemAddress, item.DataType, isBigEndian, out count, out _))
                        return false;
                    if (count == 0 || count > axis.MaxAxisPoints)
                        return false;
                    if (!TryAdvance(position, item.DataType, 1, out position))
                        return false;
                    break;

                case A2lLayoutItemKind.AxisPts when item.Axis == A2lLayoutAxis.X:
                    if (hasPoints)
                        return false;
                    if (!string.Equals(item.Addressing, "DIRECT", StringComparison.OrdinalIgnoreCase))
                        return false;
                    if (count == 0 || count > axis.MaxAxisPoints || count > Constants.MaxAxisPoints)
                        return false;
                    if (!RecordLayoutResolver.TryToCellType(item.DataType, isBigEndian, out pointsCell, out pointsSigned))
                        return false;
                    if (!TryReadCells(binBytes, mapper, itemAddress, pointsCell, pointsSigned, count, out pointsBinOffset, out rawPoints, out _))
                        return false;
                    pointsEcuAddr = itemAddress;
                    pointsReverse = item.IndexMode == A2lIndexMode.IndexDecr;
                    hasPoints = true;
                    uint advanceCount = staticOffsets ? Math.Max(count, axis.MaxAxisPoints) : count;
                    if (!TryAdvance(position, item.DataType, advanceCount, out position))
                        return false;
                    break;

                case A2lLayoutItemKind.Reserved:
                    if (!TryAdvance(position, item.DataType, 1, out position))
                        return false;
                    break;

                default:
                    return false;
            }
        }

        if (!hasPoints || rawPoints is null)
            return false;

        double[] pointsForFormat = rawPoints;
        bool reverseForFormat = pointsReverse;
        if (isDifference)
        {
            if (!TryDecodeDifferenceAxis(rawPoints, pointsReverse, out double[]? decodedRaw, out _))
                return false;
            pointsForFormat = decodedRaw!;
            reverseForFormat = false;
        }

        if (!TryFormatAxisPoints(pointsForFormat, compu!, reverseForFormat, out string[] labels, out double[]? numericValues, out bool usedRawFallback, out _))
            return false;

        AxisStorage? storage = isDifference
            ? null
            : new AxisStorage(
                pointsEcuAddr,
                pointsBinOffset,
                pointsCell,
                pointsSigned,
                compu!,
                pointsReverse,
                SharedRef: null);

        var resolvedAxis = new ResolvedAxis(
            axis.InputQuantity,
            usedRawFallback ? string.Empty : compu!.Unit,
            usedRawFallback ? 0 : compu!.Decimals,
            labels,
            numericValues,
            storage,
            IsDifferenceEncoded: isDifference,
            IsShownRaw: usedRawFallback,
            RawNote: usedRawFallback ? compu!.Note : null);

        resolved = new ResolvedAxisTable(count, resolvedAxis);
        return true;
    }

    private static bool TryResolveCharacteristic(
        A2lDocument doc,
        ReadOnlySpan<byte> binBytes,
        SegmentMapper mapper,
        IReadOnlyDictionary<string, ResolvedAxisTable> axisTables,
        IReadOnlyDictionary<string, string> folders,
        A2lCharacteristic ch,
        int mapIndex,
        out MapEntry? entry,
        out bool isShownRaw,
        out (AxisKind Kind, string? LabelReason)? xKind,
        out (AxisKind Kind, string? LabelReason)? yKind,
        out string? error)
    {
        entry = null;
        isShownRaw = false;
        xKind = null;
        yKind = null;
        error = null;

        if (!doc.RecordLayouts.TryGetValue(ch.Deposit, out A2lRecordLayout? layout))
        {
            error = $"not resolved: record layout {ch.Deposit} not found";
            return false;
        }

        int expectedDims = ch.Kind switch
        {
            A2lCharKind.Value or A2lCharKind.ValBlk => 0,
            A2lCharKind.Curve => 1,
            A2lCharKind.Map => 2,
            _ => -1,
        };

        if (ch.Axes.Count != expectedDims)
        {
            error = $"not resolved: {ch.Axes.Count} axes for a {ch.Kind}";
            return false;
        }

        for (int a = 0; a < ch.Axes.Count; a++)
        {
            A2lAxisDescr descr = ch.Axes[a];
            if (descr.Attr is not (A2lAxisAttr.StdAxis or A2lAxisAttr.ComAxis or A2lAxisAttr.FixAxis))
            {
                error = $"not resolved: axis {a} uses unsupported attribute {descr.Attr}";
                return false;
            }

            if (descr.Attr == A2lAxisAttr.StdAxis
                && !TryResolveDepositMode(descr.Deposit, doc.DefaultDepositMode, out _, out string? depErr))
            {
                error = $"not resolved: axis {a} uses {depErr}";
                return false;
            }
        }

        if (!TryApplyCalibrationOffset(ch.Address, doc.EcuCalibrationOffset, out uint startAddress))
        {
            error = "not resolved: address overflow after applying ECU_CALIBRATION_OFFSET";
            return false;
        }

        ulong position = startAddress;
        A2lAlignment alignment = RecordLayoutResolver.EffectiveAlignment(doc, layout);
        bool charBigEndian = ch.ByteOrderBigEndian ?? doc.IsBigEndian;
        bool staticOffsets = layout.StaticRecordLayout || layout.StaticAddressOffsets;

        uint?[] counts = [null, null];
        (uint EcuAddr, int BinOffset, CellType Cell, bool Signed, bool Reverse, double[] Raw)?[] inlineRaw = [null, null];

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
                {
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
                    if (!TryReadAxisCount(binBytes, mapper, itemAddress, item.DataType, axBigEndian, out uint readCount, out string? readErr))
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
                    if (!TryAdvance(position, item.DataType, 1, out position))
                    {
                        error = "not resolved: address overflow";
                        return false;
                    }

                    break;
                }

                case A2lLayoutItemKind.AxisPts:
                {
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

                    if (!TryResolveStdAxisCount(
                        layout,
                        axIdx,
                        ch.Axes[axIdx],
                        counts,
                        $"not resolved: axis {axIdx} points come before their count",
                        out uint axCount,
                        out string? countErr))
                    {
                        error = countErr;
                        return false;
                    }

                    bool axBigEndian = ch.Axes[axIdx].ByteOrderBigEndian ?? charBigEndian;
                    if (!RecordLayoutResolver.TryToCellType(item.DataType, axBigEndian, out CellType axCell, out bool axSigned))
                    {
                        error = $"not resolved: axis {axIdx} has unsupported data type {item.DataType}";
                        return false;
                    }

                    if (!TryReadCells(binBytes, mapper, itemAddress, axCell, axSigned, axCount, out int axBinOff, out double[]? axRaw, out string? axErr))
                    {
                        error = $"not resolved: {axErr}";
                        return false;
                    }

                    inlineRaw[axIdx] = (itemAddress, axBinOff, axCell, axSigned, item.IndexMode == A2lIndexMode.IndexDecr, axRaw!);
                    uint advanceCount = staticOffsets ? Math.Max(axCount, ch.Axes[axIdx].MaxAxisPoints) : axCount;
                    if (!TryAdvance(position, item.DataType, advanceCount, out position))
                    {
                        error = "not resolved: address overflow";
                        return false;
                    }

                    break;
                }

                case A2lLayoutItemKind.FncValues:
                {
                    if (hasValues)
                    {
                        error = "not resolved: layout gives the values twice";
                        return false;
                    }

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
                                if (!TryResolveStdAxisCount(
                                    layout,
                                    a,
                                    axDescr,
                                    counts,
                                    $"not resolved: STD_AXIS {a} has no count before the values",
                                    out cCount,
                                    out string? stdCountErr))
                                {
                                    error = stdCountErr;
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

                                if (!axisTables.TryGetValue(axDescr.AxisPtsRef, out ResolvedAxisTable? tbl))
                                {
                                    error = $"not resolved: axis table {axDescr.AxisPtsRef} not resolved";
                                    return false;
                                }

                                cCount = tbl.Count;
                                cMax = Math.Max(cCount, axDescr.MaxAxisPoints);
                                break;

                            case A2lAxisAttr.FixAxis:
                                if (!TryGetFixAxisCount(axDescr.FixAxis, out cCount, out string? fixErr))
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

                    uint maxCols = 1;
                    uint maxRows = 1;
                    switch (ch.Kind)
                    {
                        case A2lCharKind.Value:
                            cols = 1;
                            rows = 1;
                            maxCols = 1;
                            maxRows = 1;
                            break;
                        case A2lCharKind.ValBlk:
                            if (!TryBlockCount(ch, out cols, out string? blkErr))
                            {
                                error = $"not resolved: {blkErr}";
                                return false;
                            }

                            rows = 1;
                            maxCols = cols;
                            maxRows = 1;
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

                    valuesEcuAddr = itemAddress;
                    columnDir = isColumnDir;
                    hasValues = true;

                    ulong advanceCells = staticOffsets ? (ulong)maxCols * maxRows : totalCells;
                    if (advanceCells > uint.MaxValue)
                    {
                        error = "not resolved: size overflow";
                        return false;
                    }

                    if (!TryAdvance(position, item.DataType, (uint)advanceCells, out position))
                    {
                        error = "not resolved: address overflow";
                        return false;
                    }

                    break;
                }

                case A2lLayoutItemKind.Reserved:
                    if (!TryAdvance(position, item.DataType, 1, out position))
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

        // Ensure STD_AXIS declarations and inline layout points match 1-to-1.
        for (int a = 0; a < ch.Axes.Count; a++)
        {
            bool isStd = ch.Axes[a].Attr == A2lAxisAttr.StdAxis;
            if (isStd != inlineRaw[a].HasValue)
            {
                error = $"not resolved: axis {a}: STD_AXIS and inline points in the layout do not match";
                return false;
            }
        }

        // Empty or over-wide VAL_BLK checks.
        if (rows == 0 || cols == 0)
        {
            error = $"empty: the A2L gives it {rows} x {cols} values";
            return false;
        }

        if (ch.Kind == A2lCharKind.ValBlk && (rows > Constants.MaxAxisPoints || cols > Constants.MaxAxisPoints))
        {
            error = $"a block of more than {Constants.MaxAxisPoints} values a side ({rows} x {cols})";
            return false;
        }

        // Partial bitfield check (full-cell masks such as 0xFF/0xFFFF/0xFFFFFFFF are accepted).
        if (ch.BitMask is ulong mask)
        {
            ulong fullMask = valuesCell.ByteSize() switch
            {
                1 => 0xFFul,
                2 => 0xFFFFul,
                4 => 0xFFFF_FFFFul,
                _ => 0ul,
            };

            if (mask != fullMask)
            {
                error = $"bitfield mask (0x{mask:X}) cannot be represented as a full-cell map";
                return false;
            }
        }

        // Calibration (or flash) segment membership check.
        ulong valuesByteLen = (ulong)rows * cols * (ulong)valuesCell.ByteSize();
        ulong valuesEndEcu = valuesEcuAddr + valuesByteLen;
        if (!mapper.IsInAllowedArea(valuesEcuAddr, valuesEndEcu))
        {
            error = $"outside the calibration area: values at 0x{valuesEcuAddr:X}..0x{valuesEndEcu:X}";
            return false;
        }

        // Resolve conversion method.
        if (!CompuResolver.TryResolve(doc, ch.Conversion, ch.Format, ch.PhysUnit, out ResolvedCompu? compu, out string? compuErr))
        {
            error = $"conversion: {compuErr}";
            return false;
        }

        if (compu!.HasUnusableLinearScale)
        {
            error = $"conversion {compu.Name}: no usable linear factor";
            return false;
        }

        var notes = new List<ConversionNote>();
        LinearScale scale;
        string unit;
        int decimals;
        double minLimit;
        double maxLimit;

        if (compu.ShowsPhysical)
        {
            if (!double.IsFinite(ch.LowerLimit) || !double.IsFinite(ch.UpperLimit) || ch.LowerLimit > ch.UpperLimit)
            {
                error = $"its limits are upside down ({ch.LowerLimit} above {ch.UpperLimit})";
                return false;
            }

            scale = compu.Scale;
            unit = compu.Unit;
            decimals = compu.Decimals;
            minLimit = ch.LowerLimit;
            maxLimit = ch.UpperLimit;
        }
        else
        {
            if (!CompuResolver.TryComputeRawBounds(
                compu,
                ch.LowerLimit,
                ch.UpperLimit,
                ch.LowerLimitText,
                ch.UpperLimitText,
                valuesCell,
                valuesSigned,
                out minLimit,
                out maxLimit,
                out string? boundsErr))
            {
                error = $"limits: {boundsErr}";
                return false;
            }

            if (compu.Note is not null)
                notes.Add(compu.Note);

            isShownRaw = true;
            scale = LinearScale.Identity;
            unit = string.Empty;
            decimals = 0;
        }

        if (!scale.HasFiniteRange(valuesCell, valuesSigned))
        {
            error = $"conversion {compu.Name}: its range over the cell is past what a number can hold";
            return false;
        }

        if (ch.ReadOnly)
            notes.Add(new ConversionNote("Marked READ_ONLY in A2L."));

        // Resolve axes.
        ResolvedAxis?[] resolvedAxes = [null, null];
        for (int a = 0; a < ch.Axes.Count; a++)
        {
            A2lAxisDescr axDescr = ch.Axes[a];
            if (!TryResolveAxisDescr(doc, axDescr, inlineRaw[a], axisTables, out ResolvedAxis? rAxis, out string? axErr))
            {
                error = $"not resolved: {axErr}";
                return false;
            }

            resolvedAxes[a] = rAxis;
            if (rAxis!.IsShownRaw)
            {
                isShownRaw = true;
                if (rAxis.RawNote is { } rawNote)
                {
                    string axisLabel = a == 0 ? "X" : "Y";
                    notes.Add(new ConversionNote($"{axisLabel} axis: {rawNote.Message}"));
                }
            }
        }

        bool isScalar = ch.Kind == A2lCharKind.Value && rows == 1 && cols == 1;
        Axis? xAxis = null;
        Axis? yAxis = null;

        if (!isScalar)
        {
            if (!TryBuildModelAxis(resolvedAxes[0], (int)cols, binBytes, "X", out xAxis, out var xInfo, out string? xErr))
            {
                error = xErr;
                return false;
            }

            if (!TryBuildModelAxis(resolvedAxes[1], (int)rows, binBytes, "Y", out yAxis, out var yInfo, out string? yErr))
            {
                error = yErr;
                return false;
            }

            xKind = xInfo;
            yKind = yInfo;
        }

        bool columnMajor = columnDir && rows > 1 && cols > 1;
        Shape shape = isScalar
            ? Shape.Scalar
            : MapEntry.TableShape((int)rows, columnMajor, yAxis);

        folders.TryGetValue(ch.Name, out string? folder);

        entry = new MapEntry
        {
            Index = mapIndex,
            Name = ch.Name,
            Id = null,
            Description = ch.LongDescription,
            Folder = folder,
            Shape = shape,
            Offset = valuesBinOffset,
            Rows = (int)rows,
            Cols = (int)cols,
            ColumnMajor = columnMajor,
            Cell = valuesCell,
            Signed = valuesSigned,
            Scale = scale,
            Unit = unit,
            Decimals = decimals,
            Min = minLimit,
            Max = maxLimit,
            X = xAxis,
            Y = yAxis,
            Notes = notes,
        };

        return true;
    }

    private static bool TryResolveAxisDescr(
        A2lDocument doc,
        A2lAxisDescr descr,
        (uint EcuAddr, int BinOffset, CellType Cell, bool Signed, bool Reverse, double[] Raw)? inline,
        IReadOnlyDictionary<string, ResolvedAxisTable> axisTables,
        out ResolvedAxis? axis,
        out string? error)
    {
        axis = null;
        error = null;

        switch (descr.Attr)
        {
            case A2lAxisAttr.StdAxis:
            {
                if (inline is not { } st)
                {
                    error = "STD_AXIS inline points missing";
                    return false;
                }

                if (!TryResolveDepositMode(descr.Deposit, doc.DefaultDepositMode, out bool isDifference, out string? depErr))
                {
                    error = depErr;
                    return false;
                }

                if (!CompuResolver.TryResolve(doc, descr.Conversion, descr.Format, descr.PhysUnit, out ResolvedCompu? compu, out string? compuErr))
                {
                    error = compuErr;
                    return false;
                }

                double[] pointsForFormat = st.Raw;
                bool reverseForFormat = st.Reverse;
                if (isDifference)
                {
                    if (!TryDecodeDifferenceAxis(st.Raw, st.Reverse, out double[]? decodedRaw, out string? diffErr))
                    {
                        error = diffErr;
                        return false;
                    }

                    pointsForFormat = decodedRaw!;
                    reverseForFormat = false;
                }

                if (!TryFormatAxisPoints(pointsForFormat, compu!, reverseForFormat, out string[] labels, out double[]? numeric, out bool usedRawFallback, out string? fmtErr))
                {
                    error = fmtErr;
                    return false;
                }

                AxisStorage? storage = isDifference
                    ? null
                    : new AxisStorage(st.EcuAddr, st.BinOffset, st.Cell, st.Signed, compu!, st.Reverse, SharedRef: null);
                axis = new ResolvedAxis(
                    descr.InputQuantity,
                    usedRawFallback ? string.Empty : compu!.Unit,
                    usedRawFallback ? 0 : compu!.Decimals,
                    labels,
                    numeric,
                    storage,
                    IsDifferenceEncoded: isDifference,
                    IsShownRaw: usedRawFallback,
                    RawNote: usedRawFallback ? compu!.Note : null);
                return true;
            }

            case A2lAxisAttr.ComAxis:
            {
                string tableName = descr.AxisPtsRef ?? string.Empty;
                if (!axisTables.TryGetValue(tableName, out ResolvedAxisTable? tbl))
                {
                    error = $"axis table {tableName} not resolved";
                    return false;
                }

                ResolvedAxis shared = tbl.Axis;
                AxisStorage? sharedStorage = shared.Storage is { } ss
                    ? ss with { SharedRef = tableName }
                    : null;

                axis = shared with
                {
                    InputQuantity = !string.IsNullOrEmpty(descr.InputQuantity) ? descr.InputQuantity : shared.InputQuantity,
                    Storage = sharedStorage,
                };
                return true;
            }

            case A2lAxisAttr.FixAxis:
            {
                if (!CompuResolver.TryResolve(doc, descr.Conversion, descr.Format, descr.PhysUnit, out ResolvedCompu? compu, out string? compuErr))
                {
                    error = compuErr;
                    return false;
                }

                if (!TryBuildFixAxisRawPoints(descr.FixAxis, out double[]? rawPoints, out string? fixErr))
                {
                    error = fixErr;
                    return false;
                }

                if (!TryFormatAxisPoints(rawPoints!, compu!, reverse: false, out string[] labels, out double[]? numeric, out bool usedRawFallback, out string? fmtErr))
                {
                    error = fmtErr;
                    return false;
                }

                axis = new ResolvedAxis(
                    descr.InputQuantity,
                    usedRawFallback ? string.Empty : compu!.Unit,
                    usedRawFallback ? 0 : compu!.Decimals,
                    labels,
                    numeric,
                    Storage: null,
                    IsShownRaw: usedRawFallback,
                    RawNote: usedRawFallback ? compu!.Note : null);
                return true;
            }

            default:
                error = $"unsupported axis attribute {descr.Attr}";
                return false;
        }
    }

    private static bool TryBuildModelAxis(
        ResolvedAxis? resolved,
        int expectedCount,
        ReadOnlySpan<byte> binBytes,
        string which,
        out Axis? axis,
        out (AxisKind Kind, string? LabelReason) kindInfo,
        out string? error)
    {
        axis = null;
        kindInfo = default;
        error = null;

        if (resolved is null)
        {
            axis = new IndexAxis(expectedCount);
            kindInfo = (AxisKind.Index, null);
            return true;
        }

        if (resolved.Labels.Length != expectedCount)
        {
            error = $"{which} axis has {resolved.Labels.Length} points for {expectedCount} cells";
            return false;
        }

        if (TryBuildDataAxis(resolved, expectedCount, binBytes, out DataAxis? dataAxis, out bool isShared, out string? fallbackReason))
        {
            axis = dataAxis;
            kindInfo = (isShared ? AxisKind.Shared : AxisKind.Inline, null);
            return true;
        }

        axis = new LabelAxis(
            resolved.Labels,
            unit: resolved.Unit,
            numericValues: resolved.NumericValues,
            name: resolved.InputQuantity);
        kindInfo = (AxisKind.Label, fallbackReason);
        return true;
    }

    private static bool TryBuildDataAxis(
        ResolvedAxis resolved,
        int count,
        ReadOnlySpan<byte> binBytes,
        out DataAxis? dataAxis,
        out bool isShared,
        out string? reason)
    {
        dataAxis = null;
        isShared = false;
        reason = null;

        if (resolved.Storage is not { } st)
        {
            reason = resolved.IsDifferenceEncoded ? DifferenceAxisReason : FixedAxisReason;
            return false;
        }

        if (st.IsReverse)
        {
            reason = "axis stored in reverse order (INDEX_DECR)";
            return false;
        }

        if (!st.Compu.ShowsPhysical)
        {
            reason = st.Compu.HasUnusableLinearScale
                ? "its conversion has no usable factor"
                : st.Compu.SourceKind switch
                {
                    A2lCompuKind.RatFunc or A2lCompuKind.Form => "its conversion is a curved formula",
                    A2lCompuKind.TabVerb => "its conversion gives texts for its values",
                    A2lCompuKind.TabIntp or A2lCompuKind.TabNoIntp => "its conversion is a table",
                    _ => "its conversion is not linear",
                };
            return false;
        }

        LinearScale scale = st.Compu.Scale;
        if (!scale.HasFiniteRange(st.Cell, st.Signed))
        {
            reason = "its conversion's range is past what a number can hold";
            return false;
        }

        int step = st.Cell.ByteSize();
        long end = st.BinOffset + (long)count * step;
        if (st.BinOffset < 0 || end > binBytes.Length)
        {
            reason = "it lies past the end of the BIN";
            return false;
        }

        if (resolved.NumericValues is null || resolved.NumericValues.Length != count)
        {
            reason = "its points read by the XDF/KP rule differ from the A2L's";
            return false;
        }

        // Point-by-point verification: reading from BIN with DataAxis rule must reproduce every point identically.
        for (int i = 0; i < count; i++)
        {
            if (!st.Cell.TryReadRaw(binBytes, st.BinOffset + i * step, st.Signed, out double raw))
            {
                reason = "it lies past the end of the BIN";
                return false;
            }

            double shown = scale.ToPhysical(raw);
            if (!double.IsFinite(shown) || shown != resolved.NumericValues[i])
            {
                reason = "its points read by the XDF/KP rule differ from the A2L's";
                return false;
            }
        }

        isShared = st.SharedRef is not null;
        dataAxis = new DataAxis(
            offset: st.BinOffset,
            cell: st.Cell,
            signed: st.Signed,
            count: count,
            scale: scale,
            unit: resolved.Unit,
            decimals: resolved.Decimals,
            isShared: isShared,
            name: resolved.InputQuantity);
        return true;
    }

    private static bool TryFormatAxisPoints(
        double[] rawPoints,
        ResolvedCompu compu,
        bool reverse,
        out string[] labels,
        out double[]? numericValues,
        out bool usedRawFallback,
        out string? error)
    {
        labels = new string[rawPoints.Length];
        var nums = new double[rawPoints.Length];
        bool allNumeric = true;
        usedRawFallback = false;
        error = null;

        for (int i = 0; i < rawPoints.Length; i++)
        {
            int srcIdx = reverse ? rawPoints.Length - 1 - i : i;
            if (!compu.TryFormatPhysical(rawPoints[srcIdx], out string text, out double? num, out bool pointRaw))
            {
                error = $"axis point raw value {rawPoints[srcIdx]} could not be evaluated by conversion {compu.Name}";
                numericValues = null;
                return false;
            }

            if (pointRaw)
                usedRawFallback = true;

            labels[i] = text;
            if (num is double n && double.IsFinite(n))
                nums[i] = n;
            else
                allNumeric = false;
        }

        numericValues = allNumeric ? nums : null;
        return true;
    }

    private static bool TryGetFixAxisCount(A2lFixAxis? fix, out uint count, out string? error)
    {
        count = 0;
        error = null;

        switch (fix)
        {
            case A2lFixAxisPar par:
                count = par.Count;
                break;
            case A2lFixAxisParDist dist:
                count = dist.Count;
                break;
            case A2lFixAxisParList list:
                if (list.Values.Count > Constants.MaxAxisPoints)
                {
                    error = $"{list.Values.Count} points, more than {Constants.MaxAxisPoints} points on one axis";
                    return false;
                }

                count = (uint)list.Values.Count;
                break;
            default:
                error = "FIX_AXIS without parameters";
                return false;
        }

        if (count == 0)
        {
            error = "FIX_AXIS with 0 points";
            return false;
        }

        if (count > Constants.MaxAxisPoints)
        {
            error = $"{count} points, more than {Constants.MaxAxisPoints} points on one axis";
            return false;
        }

        return true;
    }

    private static bool TryBuildFixAxisRawPoints(A2lFixAxis? fix, out double[]? rawPoints, out string? error)
    {
        rawPoints = null;
        error = null;

        if (!TryGetFixAxisCount(fix, out uint count, out error))
            return false;

        var pts = new double[count];
        switch (fix)
        {
            case A2lFixAxisPar par:
            {
                if (par.Shift > 1023)
                {
                    error = $"FIX_AXIS_PAR shift {par.Shift} overflows double";
                    return false;
                }

                double step = Math.Pow(2.0, par.Shift);
                for (int i = 0; i < pts.Length; i++)
                {
                    double v = par.Offset + i * step;
                    if (!double.IsFinite(v))
                    {
                        error = "FIX_AXIS_PAR point is not finite";
                        return false;
                    }

                    pts[i] = v;
                }

                break;
            }

            case A2lFixAxisParDist dist:
            {
                for (int i = 0; i < pts.Length; i++)
                {
                    double v = dist.Offset + i * dist.Distance;
                    if (!double.IsFinite(v))
                    {
                        error = "FIX_AXIS_PAR_DIST point is not finite";
                        return false;
                    }

                    pts[i] = v;
                }

                break;
            }

            case A2lFixAxisParList list:
            {
                for (int i = 0; i < pts.Length; i++)
                {
                    double v = list.Values[i];
                    if (!double.IsFinite(v))
                    {
                        error = "FIX_AXIS_PAR_LIST point is not finite";
                        return false;
                    }

                    pts[i] = v;
                }

                break;
            }
        }

        rawPoints = pts;
        return true;
    }

    private static bool TryBlockCount(A2lCharacteristic ch, out uint count, out string? error)
    {
        count = 0;
        error = null;

        uint? matrixCount = null;
        if (ch.MatrixDim is { } dims)
        {
            if (!TryMatrixSize(dims, out uint m, out error))
                return false;
            matrixCount = m;
        }

        if (ch.Number.HasValue && matrixCount.HasValue && ch.Number.Value != matrixCount.Value)
        {
            error = $"NUMBER {ch.Number.Value} and MATRIX_DIM {matrixCount.Value} disagree";
            return false;
        }

        if (ch.Number.HasValue)
        {
            count = ch.Number.Value;
            return true;
        }

        if (matrixCount.HasValue)
        {
            count = matrixCount.Value;
            return true;
        }

        error = "block without NUMBER or MATRIX_DIM";
        return false;
    }

    private static bool TryMatrixSize(IReadOnlyList<uint> dims, out uint size, out string? error)
    {
        size = 0;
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
            size = 0;
            return true;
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

        size = (uint)acc;
        return true;
    }

    private static bool TryReadAxisCount(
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

        if (!RecordLayoutResolver.TryToCellType(dtype, isBigEndian, out CellType cell, out bool signed) || cell.IsFloat())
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

    private static bool TryReadCells(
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

    private static bool TryAdvance(ulong position, A2lDataType dtype, uint count, out ulong nextPosition)
    {
        uint elemSize = RecordLayoutResolver.ByteSize(dtype);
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

    private static bool TryResolveDepositMode(
        string? localDeposit,
        string? moduleDeposit,
        out bool isDifference,
        out string? error)
    {
        isDifference = false;
        error = null;

        string? effective = localDeposit ?? moduleDeposit;
        if (effective is null || string.Equals(effective, "ABSOLUTE", StringComparison.OrdinalIgnoreCase))
            return true;

        if (string.Equals(effective, "DIFFERENCE", StringComparison.OrdinalIgnoreCase))
        {
            isDifference = true;
            return true;
        }

        error = $"unsupported DEPOSIT {effective}";
        return false;
    }

    private static bool TryDecodeDifferenceAxis(
        double[] rawPoints,
        bool reverse,
        out double[]? decoded,
        out string? error)
    {
        decoded = null;
        error = null;

        var accPoints = new double[rawPoints.Length];
        double acc = 0.0;
        for (int i = 0; i < rawPoints.Length; i++)
        {
            int srcIdx = reverse ? rawPoints.Length - 1 - i : i;
            double delta = rawPoints[srcIdx];
            if (!double.IsFinite(delta))
            {
                error = "difference-encoded axis contains a non-finite value";
                return false;
            }

            acc += delta;
            if (!double.IsFinite(acc))
            {
                error = "difference-encoded axis sum overflows double";
                return false;
            }

            accPoints[i] = acc;
        }

        decoded = accPoints;
        return true;
    }

    private static bool TryApplyCalibrationOffset(uint baseAddress, long calibrationOffset, out uint effectiveAddress)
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

    private static bool TryResolveStdAxisCount(
        A2lRecordLayout layout,
        int axIdx,
        A2lAxisDescr axDescr,
        uint?[] counts,
        string missingCountError,
        out uint axCount,
        out string? error)
    {
        axCount = 0;
        error = null;

        if (counts[axIdx] is uint existing)
        {
            if (existing > Constants.MaxAxisPoints)
            {
                error = $"not resolved: {existing} points, more than {Constants.MaxAxisPoints} points on one axis";
                return false;
            }

            axCount = existing;
            return true;
        }

        A2lLayoutAxis layoutAxis = axIdx == 0 ? A2lLayoutAxis.X : A2lLayoutAxis.Y;
        if (RecordLayoutResolver.FindAxisItem(layout, A2lLayoutItemKind.NoAxisPts, layoutAxis) is not null)
        {
            error = missingCountError;
            return false;
        }

        if (RecordLayoutResolver.GetFixedAxisCount(layout, layoutAxis) is uint fixedCount)
        {
            if (fixedCount == 0 || fixedCount > axDescr.MaxAxisPoints)
            {
                error = $"not resolved: FIX_NO_AXIS_PTS {fixedCount} on axis {axIdx} outside 1..{axDescr.MaxAxisPoints}";
                return false;
            }

            if (fixedCount > Constants.MaxAxisPoints)
            {
                error = $"not resolved: {fixedCount} points, more than {Constants.MaxAxisPoints} points on one axis";
                return false;
            }

            counts[axIdx] = fixedCount;
            axCount = fixedCount;
            return true;
        }

        if (axDescr.MaxAxisPoints == 0)
        {
            error = $"not resolved: axis {axIdx} has 0 max points";
            return false;
        }

        if (axDescr.MaxAxisPoints > Constants.MaxAxisPoints)
        {
            error = $"not resolved: {axDescr.MaxAxisPoints} points, more than {Constants.MaxAxisPoints} points on one axis";
            return false;
        }

        counts[axIdx] = axDescr.MaxAxisPoints;
        axCount = axDescr.MaxAxisPoints;
        return true;
    }
}
