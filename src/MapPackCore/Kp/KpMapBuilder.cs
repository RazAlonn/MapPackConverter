using System.Globalization;

namespace MapPackCore.Kp;

/// <summary>
/// Validates deserialized WinOLS KP records and converts them into a format-neutral <see cref="MapPack"/>.
/// </summary>
internal static class KpMapBuilder
{
    private const int OrgSingle = 2;
    private const int OrgOneD = 3;
    private const int OrgTwoD = 4;
    private const int OrgTwoDInv = 5;

    private const int DsOrdinal = 0;
    private const int DsEeprom = 1;
    private const int DsEepromAdd = 2;
    private const int DsEepromSub = 3;
    private const int DsFreeEditable = 4;
    private const int DsEepromBackwards = 5;

    public static ReadResult BuildPack(
        uint version,
        List<KpRawMap> records,
        Dictionary<uint, string> folders,
        int? binLength,
        ReadOnlySpan<byte> binBytes,
        List<string> notes)
    {
        uint binSize;
        if (records.Count > 0)
        {
            uint first = records[0].ImageSize;
            if (first == 0 || first > int.MaxValue)
                return ReadResult.Fail("The maps in the KP file do not agree on a valid BIN size.");

            for (int i = 1; i < records.Count; i++)
            {
                if (records[i].ImageSize != first)
                    return ReadResult.Fail("The maps in the KP file do not agree on the BIN size.");
            }

            binSize = first;
        }
        else
        {
            binSize = binLength is int bl ? (uint)bl : 0u;
        }

        if (binLength is int expectedLen && binSize > 0 && binSize != (uint)expectedLen)
            return ReadResult.Fail($"The KP file is for a {binSize} byte BIN, but this BIN is {expectedLen} bytes.");

        var maps = new List<MapEntry>(records.Count);
        var skipped = new List<SkippedItem>();
        for (int index = 0; index < records.Count; index++)
        {
            KpRawMap rec = records[index];
            if (TryBuildMap(rec, index, binSize, binBytes, folders, out MapEntry? map, out string? reason))
            {
                maps.Add(map!);
            }
            else
            {
                string skipName = !string.IsNullOrEmpty(rec.Name) ? rec.Name : rec.Id;
                skipped.Add(new SkippedItem(index, skipName, reason!));
            }
        }

        return ReadResult.Ok(new MapPack
        {
            SourceFormat = MapFormat.Kp,
            FormatDetail = $"WinOLS KP (format {version})",
            BinSize = binSize > 0 ? binSize : null,
            Maps = maps,
            Skipped = skipped,
            Notes = notes,
            TotalItemsSeen = records.Count,
        });
    }

    private static bool TryBuildMap(
        KpRawMap rec,
        int index,
        uint binSize,
        ReadOnlySpan<byte> binBytes,
        Dictionary<uint, string> folders,
        out MapEntry? map,
        out string? reason)
    {
        map = null;

        if (!KpContainer.TryCellFromKp(rec.Dorg, rec.Width, out CellType cell))
        {
            reason = $"cell type {rec.Dorg}/{rec.Width} not supported";
            return false;
        }

        if (!TryReadSignedFlag(rec.Signed, "sign flag", out bool signed, out reason))
            return false;

        if (rec.ImageSize2 != rec.ImageSize && rec.ImageSize2 != 0)
        {
            reason = $"its two BIN sizes disagree ({rec.ImageSize} and {rec.ImageSize2})";
            return false;
        }

        // Difference and Percent are WinOLS UI diff-vs-original view toggles and do not affect BIN decoding;
        // only Reciprocal (1/x) changes the physical scaling formula.
        if (rec.Reciprocal != 0)
        {
            reason = $"WinOLS view setting not supported (1/x {rec.Reciprocal})";
            return false;
        }

        if (rec.SkipBytes != 0 || rec.LineSkipBytes != 0)
        {
            reason = $"strided map layout not supported (SkipBytes {rec.SkipBytes}, LineSkipBytes {rec.LineSkipBytes})";
            return false;
        }

        if (!TryValidateSide(rec.KpCols, "columns", out int kc, out reason) ||
            !TryValidateSide(rec.KpRows, "rows", out int kr, out reason))
        {
            return false;
        }

        if (rec.StoredCols < 0 || rec.StoredRows < 0)
        {
            reason = "negative stored dimensions";
            return false;
        }

        int sc = rec.StoredCols;
        int sr = rec.StoredRows;
        var mapNotes = new List<ConversionNote>();

        Shape shape;
        int rows;
        int cols;
        bool columnMajor;
        Axis? xAxis;
        Axis? yAxis;

        switch (rec.Org)
        {
            case OrgSingle:
                if (kc != 1 || kr != 1 || sc != 1 || sr != 1)
                {
                    reason = $"single value with sizes {kc}x{kr} (stored {sc}x{sr})";
                    return false;
                }
                shape = Shape.Scalar;
                rows = 1;
                cols = 1;
                columnMajor = false;
                xAxis = null;
                yAxis = null;
                break;

            case OrgOneD:
                if (kr != 1 || sc != kc || sr != 1)
                {
                    reason = $"curve with sizes {kc}x{kr} (stored {sc}x{sr})";
                    return false;
                }
                if (!TryConvertAxis(rec.Ax0, kc, binSize, binBytes, mapNotes, out xAxis, out reason))
                    return false;
                shape = Shape.Curve;
                rows = 1;
                cols = kc;
                columnMajor = false;
                yAxis = new IndexAxis(1);
                break;

            case OrgTwoD:
                if (sc != kc || sr != kr)
                {
                    reason = $"2D stored size ({sc}x{sr}) != ({kc}x{kr})";
                    return false;
                }
                if (!TryConvertAxis(rec.Ax0, kc, binSize, binBytes, mapNotes, out xAxis, out reason) ||
                    !TryConvertAxis(rec.Ax1, kr, binSize, binBytes, mapNotes, out yAxis, out reason))
                {
                    return false;
                }
                shape = MapEntry.TableShape(kr, columnMajor: false, yAxis);
                rows = kr;
                cols = kc;
                columnMajor = false;
                break;

            case OrgTwoDInv:
                if (sc != kr || sr != kc)
                {
                    reason = $"2D-inverse stored size ({sc}x{sr}) != ({kr}x{kc})";
                    return false;
                }
                if (!TryConvertAxis(rec.Ax1, kr, binSize, binBytes, mapNotes, out xAxis, out reason) ||
                    !TryConvertAxis(rec.Ax0, kc, binSize, binBytes, mapNotes, out yAxis, out reason))
                {
                    return false;
                }
                shape = Shape.Map;
                rows = kc;
                cols = kr;
                columnMajor = true;
                break;

            default:
                reason = $"map type {rec.Org} not supported";
                return false;
        }

        // WinOLS reads map cells strictly from Start using dimensions and cell width;
        // the stored end address may remain stale after map transfers/address shifts.
        ulong byteSize = (ulong)rows * (ulong)cols * (ulong)cell.ByteSize();
        if (!KpContainer.FitsBin(rec.Start, byteSize, binSize))
        {
            reason = $"data lies outside {binSize}-byte BIN";
            return false;
        }

        var scale = new LinearScale(rec.Factor, rec.Offset);
        if (!scale.IsFinite || scale.Factor == 0.0)
        {
            reason = "unusable factor/offset";
            return false;
        }

        if (!scale.HasFiniteRange(cell, signed))
        {
            reason = "scale range overflows f64";
            return false;
        }

        if (rec.ValueDesc.StartsWith("RATIONALFUNCTION_[", StringComparison.Ordinal) &&
            !TryCheckRationalFormula(rec.ValueDesc, rec.Factor, rec.Offset, out reason))
        {
            return false;
        }

        string unitText = ResolveUnit(rec.Unit, rec.UnknownUnitCode, mapNotes);

        string? folder = folders.TryGetValue(rec.FolderId, out string? folderName)
            ? folderName
            : null;

        map = new MapEntry
        {
            Index = index,
            Name = rec.Name,
            Id = string.IsNullOrEmpty(rec.Id) ? null : rec.Id,
            Description = rec.Comment,
            Folder = folder,
            Shape = shape,
            Offset = (int)rec.Start,
            Rows = rows,
            Cols = cols,
            ColumnMajor = columnMajor,
            Cell = cell,
            Signed = signed,
            Scale = scale,
            Unit = unitText,
            Decimals = Math.Clamp(rec.Precision, 0, 12),
            DisplayRadix = rec.Radix,
            X = xAxis,
            Y = yAxis,
            Notes = mapNotes,
        };

        reason = null;
        return true;
    }

    private static bool TryConvertAxis(
        KpRawAxis ax,
        int count,
        uint binSize,
        ReadOnlySpan<byte> binBytes,
        List<ConversionNote> notes,
        out Axis? axis,
        out string? reason)
    {
        axis = null;

        switch (ax.Source)
        {
            case DsOrdinal:
                if (ax.Reciprocal != 0)
                {
                    reason = $"axis shown as 1/x ({ax.Reciprocal}) not supported";
                    return false;
                }
                if (ax.Backwards != 0)
                {
                    if (!double.IsFinite(ax.Factor) || !double.IsFinite(ax.Offset) || ax.Factor == 0.0)
                    {
                        reason = "reversed ordinal axis has unusable scale";
                        return false;
                    }

                    var ordLabels = new string[count];
                    var ordValues = new double[count];
                    for (int i = 0; i < count; i++)
                    {
                        double val = (count - 1 - i) * ax.Factor + ax.Offset;
                        if (!double.IsFinite(val))
                        {
                            reason = "reversed ordinal axis point is not finite";
                            return false;
                        }
                        double clean = NormalizeZero(val);
                        ordValues[i] = clean;
                        ordLabels[i] = FormatCleanNumber(clean, ax.Precision, isFloat32: false);
                    }

                    string ordUnit = ResolveUnit(ax.Unit, ax.UnknownUnitCode, notes);
                    axis = new LabelAxis(ordLabels, ordUnit, ordValues, name: ax.Desc);
                    reason = null;
                    return true;
                }
                if (!KpContainer.IsClose(ax.Factor, 1.0) || ax.Offset != 0.0)
                    notes.Add(new ConversionNote($"axis \"{ax.Desc}\" has a scale but no values in the file; shown as 0, 1, 2, ..."));

                axis = new IndexAxis(count, name: ax.Desc);
                reason = null;
                return true;

            case DsEeprom:
            case DsEepromBackwards:
                if (!TryValidateEepromAxis(ax, count, binSize, out CellType cell, out bool signed, out LinearScale scale, out _, out reason))
                    return false;

                if (!scale.HasFiniteRange(cell, signed))
                {
                    reason = "axis scale range overflows f64";
                    return false;
                }

                string eepromUnit = ResolveUnit(ax.Unit, ax.UnknownUnitCode, notes);

                bool reverse = (ax.Source == DsEepromBackwards) ^ (ax.Backwards != 0);
                axis = new DataAxis(
                    offset: (int)ax.Addr,
                    cell: cell,
                    signed: signed,
                    count: count,
                    scale: scale,
                    unit: eepromUnit,
                    decimals: Math.Clamp(ax.Precision, 0, 12),
                    reverse: reverse,
                    name: ax.Desc);

                reason = null;
                return true;

            case DsEepromAdd:
            case DsEepromSub:
                return TryDecodeCumulativeAxis(ax, count, binSize, binBytes, notes, out axis, out reason);

            case DsFreeEditable:
                return TryDecodeFreeEditableAxis(ax, count, notes, out axis, out reason);

            default:
                reason = $"axis dataSource {ax.Source} not supported";
                return false;
        }
    }

    private static bool TryDecodeFreeEditableAxis(
        KpRawAxis ax,
        int count,
        List<ConversionNote> notes,
        out Axis? axis,
        out string? reason)
    {
        axis = null;

        if (ax.Reciprocal != 0)
        {
            reason = $"axis shown as 1/x ({ax.Reciprocal}) not supported";
            return false;
        }

        if (!KpContainer.TryCellFromKp(ax.Dorg, ax.Width, out CellType cell))
        {
            reason = $"free-editable axis cell type {ax.Dorg}/{ax.Width} not supported";
            return false;
        }

        if (!TryReadSignedFlag(ax.Signed, "axis signed flag", out bool freeSigned, out reason))
            return false;

        if (!double.IsFinite(ax.Factor) || ax.Factor == 0.0 || !double.IsFinite(ax.Offset))
        {
            reason = "free-editable axis has unusable scale";
            return false;
        }

        int step = cell.ByteSize();
        long expectedBytes = (long)count * step;
        if (ax.Values.Length != expectedBytes)
        {
            reason = $"free-editable axis has {ax.Values.Length} bytes for {count} points ({step}-byte cells)";
            return false;
        }

        bool isFloat32 = cell is CellType.F32Lo or CellType.F32Hi;
        var labels = new string[count];
        var numericValues = new double[count];
        ReadOnlySpan<byte> rawSpan = ax.Values;

        for (int i = 0; i < count; i++)
        {
            int srcIdx = ax.Backwards != 0 ? count - 1 - i : i;
            if (!cell.TryReadRaw(rawSpan, srcIdx * step, freeSigned, out double rawVal) || !double.IsFinite(rawVal))
            {
                reason = "free-editable axis point is not a finite number";
                return false;
            }

            double phys = rawVal * ax.Factor + ax.Offset;
            if (!double.IsFinite(phys))
            {
                reason = "free-editable axis point is not a finite number";
                return false;
            }

            double clean = NormalizeZero(phys);
            numericValues[i] = clean;
            labels[i] = FormatCleanNumber(clean, ax.Precision, isFloat32);
        }

        string freeUnit = ResolveUnit(ax.Unit, ax.UnknownUnitCode, notes);

        axis = new LabelAxis(labels, freeUnit, numericValues, name: ax.Desc);
        reason = null;
        return true;
    }

    private static bool TryDecodeCumulativeAxis(
        KpRawAxis ax,
        int count,
        uint binSize,
        ReadOnlySpan<byte> binBytes,
        List<ConversionNote> notes,
        out Axis? axis,
        out string? reason)
    {
        axis = null;

        if (!TryValidateEepromAxis(ax, count, binSize, out CellType cell, out bool signed, out LinearScale scale, out ulong axBytes, out reason))
            return false;

        if (cell is CellType.F32Lo or CellType.F32Hi)
        {
            reason = $"cumulative axis cell type {ax.Dorg}/{ax.Width} not supported";
            return false;
        }

        int step = cell.ByteSize();
        if (ax.Source == DsEepromSub && step is not (1 or 2))
        {
            reason = $"EEPROM-subtract axis cell width {step} not supported";
            return false;
        }

        if (binBytes.IsEmpty)
        {
            reason = $"axis dataSource {ax.Source} (EEPROM add/subtract) requires the matching BIN file to decode";
            return false;
        }

        if (!KpContainer.FitsBin(ax.Addr, axBytes, (uint)binBytes.Length))
        {
            reason = $"axis at 0x{ax.Addr:X} lies outside {binBytes.Length}-byte BIN";
            return false;
        }

        double[] values = new double[count];
        for (int i = 0; i < count; i++)
        {
            if (!cell.TryReadRaw(binBytes, (int)ax.Addr + i * step, signed, out double v) || !double.IsFinite(v))
            {
                reason = "axis contains an unreadable or non-finite BIN value";
                return false;
            }
            values[i] = v;
        }

        if (ax.Source == DsEepromAdd)
        {
            double acc = 0.0;
            for (int i = 0; i < count; i++)
            {
                acc += values[i];
                values[i] = acc;
            }
        }
        else
        {
            // WinOLS starts EEPROM-subtract axes at 65536 for 16-bit cells and 256 for 8-bit cells.
            double acc = step == 2 ? 65536.0 : 256.0;
            for (int i = count - 1; i >= 0; i--)
            {
                acc -= values[i];
                values[i] = acc;
            }
        }

        if (ax.Backwards != 0)
            Array.Reverse(values);

        string[] labels = new string[count];
        for (int i = 0; i < count; i++)
        {
            double phys = values[i] * scale.Factor + scale.Offset;
            if (!double.IsFinite(phys))
            {
                reason = "decoded axis point is not a finite number";
                return false;
            }
            double clean = NormalizeZero(phys);
            values[i] = clean;
            labels[i] = FormatCleanNumber(clean, ax.Precision, isFloat32: false);
        }

        string unit = ResolveUnit(ax.Unit, ax.UnknownUnitCode, notes);

        notes.Add(new ConversionNote($"axis \"{ax.Desc}\" ({(ax.Source == DsEepromAdd ? "EEPROM add" : "EEPROM subtract")}) decoded from BIN to fixed breakpoints"));
        axis = new LabelAxis(labels, unit, values, name: ax.Desc);
        reason = null;
        return true;
    }

    private static bool TryValidateEepromAxis(
        KpRawAxis ax,
        int count,
        uint binSize,
        out CellType cell,
        out bool signed,
        out LinearScale scale,
        out ulong axBytes,
        out string? reason)
    {
        cell = default;
        signed = false;
        scale = default;
        axBytes = 0;

        if (ax.Reciprocal != 0)
        {
            reason = $"axis shown as 1/x ({ax.Reciprocal}) not supported";
            return false;
        }
        if (ax.SkipBytes != 0)
        {
            reason = $"strided axis (SkipBytes {ax.SkipBytes}) not supported";
            return false;
        }
        if (!KpContainer.TryCellFromKp(ax.Dorg, ax.Width, out cell))
        {
            reason = $"axis cell type {ax.Dorg}/{ax.Width} not supported";
            return false;
        }
        if (!TryReadSignedFlag(ax.Signed, "axis signed flag", out signed, out reason))
            return false;

        scale = new LinearScale(ax.Factor, ax.Offset);
        if (!scale.IsFinite || scale.Factor == 0.0)
        {
            reason = "axis has unusable scale";
            return false;
        }

        axBytes = (ulong)count * (ulong)cell.ByteSize();
        if (!KpContainer.FitsBin(ax.Addr, axBytes, binSize))
        {
            reason = $"axis at 0x{ax.Addr:X} lies outside {binSize}-byte BIN";
            return false;
        }

        reason = null;
        return true;
    }

    private static bool TryReadSignedFlag(byte flag, string label, out bool signed, out string? reason)
    {
        switch (flag)
        {
            case 0:
                signed = false;
                reason = null;
                return true;
            case 1:
                signed = true;
                reason = null;
                return true;
            default:
                signed = false;
                reason = $"{label} {flag} invalid";
                return false;
        }
    }

    private static bool TryValidateSide(int value, string what, out int result, out string? reason)
    {
        if (value < 0)
        {
            result = 0;
            reason = $"negative {what} ({value})";
            return false;
        }

        if (value == 0 || value > Constants.MaxAxisPoints)
        {
            result = 0;
            reason = $"{what} {value} outside 1..={Constants.MaxAxisPoints}";
            return false;
        }

        result = value;
        reason = null;
        return true;
    }

    private static string ResolveUnit(string unit, int unknownCode, List<ConversionNote> notes)
    {
        if (unknownCode == 0)
            return unit;

        notes.Add(new ConversionNote($"unit number {unknownCode} is not known; no unit shown"));
        return string.Empty;
    }

    private static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;

    private static bool TryCheckRationalFormula(string formula, double factor, double offset, out string? reason)
    {
        reason = null;
        const string prefix = "RATIONALFUNCTION_[";
        if (!formula.EndsWith(']'))
        {
            reason = $"its formula \"{formula}\" is of a kind not checked";
            return false;
        }

        string inner = formula[prefix.Length..^1];
        string[] parts = inner.Split(';');
        if (parts.Length != 6)
        {
            reason = $"its formula \"{formula}\" is not a straight line";
            return false;
        }

        Span<double> coeffs = stackalloc double[6];
        for (int i = 0; i < 6; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out coeffs[i]) ||
                !double.IsFinite(coeffs[i]))
            {
                reason = $"its formula \"{formula}\" cannot be read";
                return false;
            }
        }

        if (coeffs[0] != 0.0 || coeffs[3] != 0.0 || coeffs[4] != 0.0 || coeffs[1] == 0.0 || coeffs[5] == 0.0)
        {
            reason = $"its formula \"{formula}\" is not a straight line";
            return false;
        }

        double expectedFactor = coeffs[5] / coeffs[1];
        double expectedOffset = -coeffs[2] / coeffs[1];
        if (expectedFactor == 0.0 || !double.IsFinite(expectedFactor) || !double.IsFinite(expectedOffset))
        {
            reason = $"its formula \"{formula}\" is not a straight line";
            return false;
        }

        if (!KpContainer.IsCloseRelative(expectedFactor, factor) || !KpContainer.IsClose(expectedOffset, offset))
        {
            reason = $"its formula \"{formula}\" disagrees with its factor and offset";
            return false;
        }

        return true;
    }

    private static string FormatCleanNumber(double value, int precision, bool isFloat32)
    {
        if (value == 0.0)
            return "0";

        int digits = Math.Clamp(precision, 6, 12);
        if (Math.Abs(value) < 1e15)
        {
            string formatted = value.ToString($"F{digits}", CultureInfo.InvariantCulture);
            if (formatted.Contains('.'))
                formatted = formatted.TrimEnd('0').TrimEnd('.');
            if (formatted == "-0")
                formatted = "0";

            if (formatted != "0" &&
                double.TryParse(formatted, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
            {
                double tol = isFloat32 ? 1e-6 : 1e-9;
                if (Math.Abs(parsed - value) <= tol * Math.Abs(value))
                    return formatted;
            }
        }

        if (isFloat32)
        {
            float asFloat = (float)value;
            if ((double)asFloat == value)
                return asFloat.ToString("G", CultureInfo.InvariantCulture);
            return value.ToString("G9", CultureInfo.InvariantCulture);
        }

        return value.ToString("G15", CultureInfo.InvariantCulture);
    }
}
