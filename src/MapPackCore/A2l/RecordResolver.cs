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

    private readonly record struct CharacteristicCompu(
        LinearScale Scale,
        string Unit,
        int Decimals,
        double MinLimit,
        double MaxLimit,
        bool IsShownRaw);

    public static A2lResolutionOutput ResolveAll(
        A2lDocument doc,
        ReadOnlySpan<byte> binBytes,
        SegmentMapper mapper)
    {
        IReadOnlyDictionary<string, string> folders = FunctionTree.BuildFolderMap(doc);
        IReadOnlyDictionary<string, A2lResolvedAxisTable> axisTables = A2lAxisResolver.ResolveAllAxisPts(doc, binBytes, mapper);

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
                i,
                out MapEntry? entry,
                out bool isShownRaw,
                out (A2lAxisKind Kind, string? LabelReason)? xKind,
                out (A2lAxisKind Kind, string? LabelReason)? yKind,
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
        (A2lAxisKind Kind, string? LabelReason)? info,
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
            case A2lAxisKind.Inline:
                inlineAxes++;
                break;
            case A2lAxisKind.Shared:
                sharedAxes++;
                break;
            case A2lAxisKind.Index:
                indexAxes++;
                break;
            case A2lAxisKind.Label:
                labelAxes++;
                string key = v.LabelReason ?? "fixed labels";
                labelReasons[key] = labelReasons.TryGetValue(key, out int cur) ? cur + 1 : 1;
                break;
        }
    }

    private static bool TryResolveCharacteristic(
        A2lDocument doc,
        ReadOnlySpan<byte> binBytes,
        SegmentMapper mapper,
        IReadOnlyDictionary<string, A2lResolvedAxisTable> axisTables,
        IReadOnlyDictionary<string, string> folders,
        A2lCharacteristic ch,
        int mapIndex,
        out MapEntry? entry,
        out bool isShownRaw,
        out (A2lAxisKind Kind, string? LabelReason)? xKind,
        out (A2lAxisKind Kind, string? LabelReason)? yKind,
        out string? error)
    {
        entry = null;
        isShownRaw = false;
        xKind = null;
        yKind = null;

        if (!TryValidateCharacteristicHeader(doc, ch, out A2lRecordLayout? layout, out error))
            return false;

        if (!CharacteristicLayoutWalker.TryWalk(doc, binBytes, mapper, axisTables, ch, layout!, out CharacteristicLayoutResult? walked, out error))
            return false;

        if (!TryValidateResolvedValues(ch, walked!, mapper, out error))
            return false;

        var notes = new List<ConversionNote>();
        if (!TryResolveCharacteristicCompu(doc, ch, walked!.ValuesCell, walked.ValuesSigned, notes, out CharacteristicCompu compu, out error))
            return false;

        isShownRaw = compu.IsShownRaw;
        if (ch.ReadOnly)
            notes.Add(new ConversionNote("Marked READ_ONLY in A2L."));

        A2lResolvedAxis?[] resolvedAxes = [null, null];
        for (int a = 0; a < ch.Axes.Count; a++)
        {
            if (!A2lAxisResolver.TryResolveAxisDescr(doc, ch.Axes[a], walked.InlineRaw[a], axisTables, out A2lResolvedAxis? rAxis, out string? axErr))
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

        bool isScalar = ch.Kind == A2lCharKind.Value && walked.Rows == 1 && walked.Cols == 1;
        Axis? xAxis = null;
        Axis? yAxis = null;

        if (!isScalar)
        {
            if (!A2lAxisResolver.TryBuildModelAxis(resolvedAxes[0], (int)walked.Cols, binBytes, "X", out xAxis, out var xInfo, out error))
                return false;

            if (!A2lAxisResolver.TryBuildModelAxis(resolvedAxes[1], (int)walked.Rows, binBytes, "Y", out yAxis, out var yInfo, out error))
                return false;

            xKind = xInfo;
            yKind = yInfo;
        }

        bool columnMajor = walked.ColumnDir && walked.Rows > 1 && walked.Cols > 1;
        Shape shape = isScalar
            ? Shape.Scalar
            : MapEntry.TableShape((int)walked.Rows, columnMajor, yAxis);

        folders.TryGetValue(ch.Name, out string? folder);

        entry = new MapEntry
        {
            Index = mapIndex,
            Name = ch.Name,
            Id = null,
            Description = ch.LongDescription,
            Folder = folder,
            Shape = shape,
            Offset = walked.ValuesBinOffset,
            Rows = (int)walked.Rows,
            Cols = (int)walked.Cols,
            ColumnMajor = columnMajor,
            Cell = walked.ValuesCell,
            Signed = walked.ValuesSigned,
            Scale = compu.Scale,
            Unit = compu.Unit,
            Decimals = compu.Decimals,
            Min = compu.MinLimit,
            Max = compu.MaxLimit,
            X = xAxis,
            Y = yAxis,
            Notes = notes,
        };

        return true;
    }

    private static bool TryValidateCharacteristicHeader(
        A2lDocument doc,
        A2lCharacteristic ch,
        out A2lRecordLayout? layout,
        out string? error)
    {
        error = null;
        if (!doc.RecordLayouts.TryGetValue(ch.Deposit, out layout))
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

            if (descr.Attr == A2lAxisAttr.StdAxis &&
                !A2lAxisResolver.TryResolveDepositMode(descr.Deposit, doc.DefaultDepositMode, out _, out string? depErr))
            {
                error = $"not resolved: axis {a} uses {depErr}";
                return false;
            }
        }

        return true;
    }

    private static bool TryValidateResolvedValues(
        A2lCharacteristic ch,
        CharacteristicLayoutResult walked,
        SegmentMapper mapper,
        out string? error)
    {
        error = null;

        // Ensure STD_AXIS declarations and inline layout points match 1-to-1.
        for (int a = 0; a < ch.Axes.Count; a++)
        {
            bool isStd = ch.Axes[a].Attr == A2lAxisAttr.StdAxis;
            if (isStd != walked.InlineRaw[a].HasValue)
            {
                error = $"not resolved: axis {a}: STD_AXIS and inline points in the layout do not match";
                return false;
            }
        }

        // Empty or over-wide VAL_BLK checks.
        if (walked.Rows == 0 || walked.Cols == 0)
        {
            error = $"empty: the A2L gives it {walked.Rows} x {walked.Cols} values";
            return false;
        }

        if (ch.Kind == A2lCharKind.ValBlk && (walked.Rows > Constants.MaxAxisPoints || walked.Cols > Constants.MaxAxisPoints))
        {
            error = $"a block of more than {Constants.MaxAxisPoints} values a side ({walked.Rows} x {walked.Cols})";
            return false;
        }

        // Partial bitfield check (full-cell masks on integer cells are accepted; bitmasks on floats are rejected).
        if (ch.BitMask is ulong mask)
        {
            if (walked.ValuesCell.IsFloat())
            {
                error = $"bitfield mask (0x{mask:X}) is not valid on floating-point values";
                return false;
            }

            ulong? fullMask = walked.ValuesCell.ByteSize() switch
            {
                1 => 0xFFul,
                2 => 0xFFFFul,
                4 => 0xFFFF_FFFFul,
                _ => null,
            };

            if (fullMask is null || mask != fullMask.Value)
            {
                error = $"bitfield mask (0x{mask:X}) cannot be represented as a full-cell map";
                return false;
            }
        }

        // Calibration (or flash) segment membership check for values and inline STD_AXIS items.
        ulong valuesByteLen = (ulong)walked.Rows * walked.Cols * (ulong)walked.ValuesCell.ByteSize();
        ulong valuesEndEcu = walked.ValuesEcuAddr + valuesByteLen;
        if (!mapper.IsInAllowedArea(walked.ValuesEcuAddr, valuesEndEcu))
        {
            error = $"outside the calibration area: values at 0x{walked.ValuesEcuAddr:X}..0x{valuesEndEcu:X}";
            return false;
        }

        for (int a = 0; a < ch.Axes.Count; a++)
        {
            string axisLabel = a == 0 ? "X" : "Y";
            if (walked.InlineCountRanges[a] is { } countRange &&
                !mapper.IsInAllowedArea(countRange.Start, countRange.End))
            {
                error = $"outside the calibration area: {axisLabel} axis count at 0x{countRange.Start:X}..0x{countRange.End:X}";
                return false;
            }

            if (walked.InlineRaw[a] is { } inlineAxis)
            {
                ulong axisEndEcu = inlineAxis.EcuAddr + (ulong)inlineAxis.Raw.Length * (ulong)inlineAxis.Cell.ByteSize();
                if (!mapper.IsInAllowedArea(inlineAxis.EcuAddr, axisEndEcu))
                {
                    error = $"outside the calibration area: {axisLabel} axis points at 0x{inlineAxis.EcuAddr:X}..0x{axisEndEcu:X}";
                    return false;
                }
            }
        }

        return true;
    }

    private static bool TryResolveCharacteristicCompu(
        A2lDocument doc,
        A2lCharacteristic ch,
        CellType valuesCell,
        bool valuesSigned,
        List<ConversionNote> notes,
        out CharacteristicCompu result,
        out string? error)
    {
        result = default;
        error = null;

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

        LinearScale scale;
        string unit;
        int decimals;
        double minLimit;
        double maxLimit;
        bool isShownRaw = false;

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
            decimals = valuesCell.IsFloat() ? compu.Decimals : 0;
        }

        if (!scale.HasFiniteRange(valuesCell, valuesSigned))
        {
            error = $"conversion {compu.Name}: its range over the cell is past what a number can hold";
            return false;
        }

        result = new CharacteristicCompu(scale, unit, decimals, minLimit, maxLimit, isShownRaw);
        return true;
    }
}
