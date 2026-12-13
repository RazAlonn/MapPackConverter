using System.Globalization;

namespace MapPackCore.A2l;

internal enum A2lAxisKind : byte
{
    Inline,
    Shared,
    Label,
    Index,
}

internal readonly record struct A2lInlineAxisData(
    uint EcuAddr,
    int BinOffset,
    CellType Cell,
    bool Signed,
    bool Reverse,
    double[] Raw);

internal sealed record A2lAxisStorage(
    uint EcuAddress,
    int BinOffset,
    CellType Cell,
    bool Signed,
    ResolvedCompu Compu,
    bool IsReverse,
    string? SharedRef);

internal sealed record A2lResolvedAxis(
    string InputQuantity,
    string Unit,
    int Decimals,
    string[] Labels,
    double[]? NumericValues,
    A2lAxisStorage? Storage,
    bool IsDifferenceEncoded = false,
    bool IsShownRaw = false,
    ConversionNote? RawNote = null);

internal sealed record A2lResolvedAxisTable(
    uint Count,
    uint MaxAxisPoints,
    A2lResolvedAxis Axis,
    double[] RawPoints,
    bool Reverse,
    bool IsDifference,
    string DefaultConversion,
    string? DefaultFormat,
    string? DefaultPhysUnit);

/// <summary>Resolves ASAP2 AXIS_PTS tables, AXIS_DESCR blocks (STD/COM/FIX), and model Axis representations.</summary>
internal static class A2lAxisResolver
{
    public static Dictionary<string, A2lResolvedAxisTable> ResolveAllAxisPts(
        A2lDocument doc,
        ReadOnlySpan<byte> binBytes,
        SegmentMapper mapper)
    {
        var axisTables = new Dictionary<string, A2lResolvedAxisTable>(doc.AxisPts.Count, StringComparer.Ordinal);
        foreach (A2lAxisPts axisPts in doc.AxisPts.Values)
        {
            if (TryResolveAxisPts(doc, binBytes, mapper, axisPts, out A2lResolvedAxisTable? table))
                axisTables[axisPts.Name] = table!;
        }

        return axisTables;
    }

    public static bool TryResolveAxisDescr(
        A2lDocument doc,
        A2lAxisDescr descr,
        A2lInlineAxisData? inline,
        IReadOnlyDictionary<string, A2lResolvedAxisTable> axisTables,
        out A2lResolvedAxis? axis,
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

                A2lAxisStorage? storage = isDifference
                    ? null
                    : new A2lAxisStorage(st.EcuAddr, st.BinOffset, st.Cell, st.Signed, compu!, st.Reverse, SharedRef: null);
                axis = new A2lResolvedAxis(
                    NormalizeInputQuantity(descr.InputQuantity),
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
                if (!axisTables.TryGetValue(tableName, out A2lResolvedAxisTable? tbl))
                {
                    error = $"axis table {tableName} not resolved";
                    return false;
                }

                string descrInputQty = NormalizeInputQuantity(descr.InputQuantity);
                string effectiveInputQty = !string.IsNullOrEmpty(descrInputQty)
                    ? descrInputQty
                    : tbl.Axis.InputQuantity;

                string effectiveConversion = !string.IsNullOrEmpty(descr.Conversion) &&
                                             !string.Equals(descr.Conversion, "NO_COMPU_METHOD", StringComparison.Ordinal)
                    ? descr.Conversion
                    : tbl.DefaultConversion;
                string? effectiveFormat = descr.Format ?? tbl.DefaultFormat;
                string? effectiveUnit = descr.PhysUnit ?? tbl.DefaultPhysUnit;

                if (string.Equals(effectiveConversion, tbl.DefaultConversion, StringComparison.Ordinal) &&
                    string.Equals(effectiveFormat, tbl.DefaultFormat, StringComparison.Ordinal) &&
                    string.Equals(effectiveUnit, tbl.DefaultPhysUnit, StringComparison.Ordinal))
                {
                    A2lResolvedAxis shared = tbl.Axis;
                    A2lAxisStorage? sharedStorage = shared.Storage is { } ss
                        ? ss with { SharedRef = tableName }
                        : null;

                    axis = shared with
                    {
                        InputQuantity = effectiveInputQty,
                        Storage = sharedStorage,
                    };
                    return true;
                }

                if (!CompuResolver.TryResolve(doc, effectiveConversion, effectiveFormat, effectiveUnit, out ResolvedCompu? compu, out string? compuErr))
                {
                    error = compuErr;
                    return false;
                }

                if (!TryFormatAxisPoints(tbl.RawPoints, compu!, tbl.Reverse, out string[] labels, out double[]? numeric, out bool usedRawFallback, out string? fmtErr))
                {
                    error = fmtErr;
                    return false;
                }

                A2lAxisStorage? storage = tbl.Axis.Storage is { } baseStorage
                    ? baseStorage with { Compu = compu!, SharedRef = tableName }
                    : null;

                axis = new A2lResolvedAxis(
                    effectiveInputQty,
                    usedRawFallback ? string.Empty : compu!.Unit,
                    usedRawFallback ? 0 : compu!.Decimals,
                    labels,
                    numeric,
                    storage,
                    IsDifferenceEncoded: tbl.IsDifference,
                    IsShownRaw: usedRawFallback,
                    RawNote: usedRawFallback ? compu!.Note : null);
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

                axis = new A2lResolvedAxis(
                    NormalizeInputQuantity(descr.InputQuantity),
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

    public static bool TryBuildModelAxis(
        A2lResolvedAxis? resolved,
        int expectedCount,
        ReadOnlySpan<byte> binBytes,
        string which,
        out Axis? axis,
        out (A2lAxisKind Kind, string? LabelReason) kindInfo,
        out string? error)
    {
        axis = null;
        kindInfo = default;
        error = null;

        if (resolved is null)
        {
            axis = new IndexAxis(expectedCount);
            kindInfo = (A2lAxisKind.Index, null);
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
            kindInfo = (isShared ? A2lAxisKind.Shared : A2lAxisKind.Inline, null);
            return true;
        }

        axis = new LabelAxis(
            resolved.Labels,
            unit: resolved.Unit,
            numericValues: resolved.NumericValues,
            name: resolved.InputQuantity);
        kindInfo = (A2lAxisKind.Label, fallbackReason);
        return true;
    }

    public static bool TryGetFixAxisCount(A2lFixAxis? fix, out uint count, out string? error)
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

    public static bool TryResolveDepositMode(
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

    public static bool TryResolveStdAxisCount(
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

    private static bool TryResolveAxisPts(
        A2lDocument doc,
        ReadOnlySpan<byte> binBytes,
        SegmentMapper mapper,
        A2lAxisPts axis,
        out A2lResolvedAxisTable? resolved)
    {
        resolved = null;

        if (!TryResolveDepositMode(axis.DepositMode, doc.DefaultDepositMode, out bool isDifference, out _))
            return false;

        if (!doc.RecordLayouts.TryGetValue(axis.Deposit, out A2lRecordLayout? layout))
            return false;

        if (!CompuResolver.TryResolve(doc, axis.Conversion, axis.Format, axis.PhysUnit, out ResolvedCompu? compu, out _))
            return false;

        if (!RecordLayoutResolver.TryApplyCalibrationOffset(axis.Address, doc.EcuCalibrationOffset, out uint startAddress))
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
                    if (!RecordLayoutResolver.TryReadAxisCount(binBytes, mapper, itemAddress, item.DataType, isBigEndian, out count, out _))
                        return false;
                    if (!mapper.IsInAllowedArea(itemAddress, itemAddress + (ulong)RecordLayoutResolver.ByteSize(item.DataType)))
                        return false;
                    if (count == 0 || count > axis.MaxAxisPoints)
                        return false;
                    if (!RecordLayoutResolver.TryAdvance(position, item.DataType, 1, out position))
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
                    if (!mapper.IsInAllowedArea(itemAddress, itemAddress + (ulong)count * (ulong)pointsCell.ByteSize()))
                        return false;
                    if (!RecordLayoutResolver.TryReadCells(binBytes, mapper, itemAddress, pointsCell, pointsSigned, count, out pointsBinOffset, out rawPoints, out _))
                        return false;
                    pointsEcuAddr = itemAddress;
                    pointsReverse = item.IndexMode == A2lIndexMode.IndexDecr;
                    hasPoints = true;
                    uint advanceCount = staticOffsets ? Math.Max(count, axis.MaxAxisPoints) : count;
                    if (!RecordLayoutResolver.TryAdvance(position, item.DataType, advanceCount, out position))
                        return false;
                    break;

                case A2lLayoutItemKind.Reserved:
                    if (!RecordLayoutResolver.TryAdvance(position, item.DataType, 1, out position))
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

        A2lAxisStorage? storage = isDifference
            ? null
            : new A2lAxisStorage(
                pointsEcuAddr,
                pointsBinOffset,
                pointsCell,
                pointsSigned,
                compu!,
                pointsReverse,
                SharedRef: null);

        var resolvedAxis = new A2lResolvedAxis(
            NormalizeInputQuantity(axis.InputQuantity),
            usedRawFallback ? string.Empty : compu!.Unit,
            usedRawFallback ? 0 : compu!.Decimals,
            labels,
            numericValues,
            storage,
            IsDifferenceEncoded: isDifference,
            IsShownRaw: usedRawFallback,
            RawNote: usedRawFallback ? compu!.Note : null);

        resolved = new A2lResolvedAxisTable(
            count,
            axis.MaxAxisPoints,
            resolvedAxis,
            pointsForFormat,
            reverseForFormat,
            isDifference,
            axis.Conversion,
            axis.Format,
            axis.PhysUnit);
        return true;
    }

    private static bool TryBuildDataAxis(
        A2lResolvedAxis resolved,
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
            reason = resolved.IsDifferenceEncoded ? RecordResolver.DifferenceAxisReason : RecordResolver.FixedAxisReason;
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

        if (usedRawFallback)
        {
            // Any point falling back to raw clears the unit and marks the axis raw-shown,
            // so format all points as raw to avoid mixing physical and raw values.
            for (int i = 0; i < rawPoints.Length; i++)
            {
                int srcIdx = reverse ? rawPoints.Length - 1 - i : i;
                double raw = rawPoints[srcIdx];
                labels[i] = FormatRawAxisValue(raw);
                nums[i] = raw;
            }

            numericValues = nums;
            return true;
        }

        numericValues = allNumeric ? nums : null;
        return true;
    }

    private static string NormalizeInputQuantity(string? inputQuantity) =>
        string.IsNullOrWhiteSpace(inputQuantity) ||
        string.Equals(inputQuantity, "NO_INPUT_QUANTITY", StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : inputQuantity;

    private static string FormatRawAxisValue(double value)
    {
        if (Math.Truncate(value) == value)
            return ResolvedCompu.FormatNumber(value, 0);
        return value.ToString("G9", CultureInfo.InvariantCulture);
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
}
