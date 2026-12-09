using System.Globalization;
using System.Text;

namespace MapPackCore.Xdf;

internal readonly record struct XdfWriteCounts(
    int MapsWritten,
    int EepromAxes,
    int LabelAxes,
    int IndexAxes);

internal static class XdfWriter
{
    private enum EmittedAxisKind
    {
        Eeprom,
        Label,
        Index,
    }

    public static WriteResult Write(MapPack pack, XdfWriteOptions options) =>
        Write(pack, options, out _);

    internal static WriteResult Write(MapPack pack, XdfWriteOptions options, out XdfWriteCounts counts)
    {
        counts = default;
        int limit = Math.Min(options.MaxBytes, Constants.MaxXdfBytes);
        if (limit <= 0)
            return WriteResult.Fail("Maximum XDF byte size must be positive.");

        uint binSize = options.BinSize is > 0 ? options.BinSize.Value
            : pack.BinSize is > 0 ? pack.BinSize.Value
            : options.VerifyBin is { Length: > 0 } verify ? (uint)verify.Length
            : 0;
        var notes = new List<string>();
        var skipped = new List<SkippedItem>();

        var categoryNames = pack.Maps
            .Where(m => !string.IsNullOrEmpty(m.Folder))
            .Select(m => m.Folder!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n.ToLowerInvariant(), StringComparer.Ordinal)
            .ThenBy(n => n, StringComparer.Ordinal)
            .ToList();

        var categoryIndex = new Dictionary<string, int>(categoryNames.Count, StringComparer.Ordinal);
        for (int i = 0; i < categoryNames.Count; i++)
            categoryIndex[categoryNames[i]] = i;

        var sb = new StringBuilder(Math.Min(limit, Math.Max(4096, pack.Maps.Count * 512)));
        sb.Append("<XDFFORMAT version=\"1.80\">\n");
        sb.Append("  <XDFHEADER>\n");
        sb.Append("    <flags>0x1</flags>\n");
        sb.Append("    <deftitle>").Append(Escape(options.Title)).Append("</deftitle>\n");
        sb.Append("    <description>").Append(Escape(options.Description)).Append("</description>\n");
        sb.Append("    <BASEOFFSET offset=\"0\" subtract=\"0\" />\n");
        sb.Append("    <DEFAULTS datasizeinbits=\"8\" sigdigits=\"2\" outputtype=\"1\" signed=\"0\" lsbfirst=\"0\" float=\"0\" />\n");
        sb.Append("    <REGION type=\"0xFFFFFFFF\" startaddress=\"0x0\"");
        if (binSize > 0)
            sb.Append(" size=\"0x").Append(binSize.ToString("X", CultureInfo.InvariantCulture)).Append('"');
        sb.Append(" regionflags=\"0x0\" name=\"Binary File\" desc=\"BIN the map pack was made on\" />\n");

        for (int i = 0; i < categoryNames.Count; i++)
        {
            sb.Append("    <CATEGORY index=\"0x")
                .Append(i.ToString("X", CultureInfo.InvariantCulture))
                .Append("\" name=\"")
                .Append(Escape(categoryNames[i]))
                .Append("\" />\n");
        }

        sb.Append("  </XDFHEADER>\n");

        if (sb.Length > limit)
            return WriteResult.Fail($"The XDF would exceed the maximum size of {limit} bytes.");

        ReadOnlySpan<byte> verifyBin = options.VerifyBin.HasValue ? options.VerifyBin.Value.Span : ReadOnlySpan<byte>.Empty;
        bool hasVerifyBin = options.VerifyBin.HasValue;

        int uid = 1;
        int mapsWritten = 0;
        int eepromAxes = 0;
        int labelAxes = 0;
        int indexAxes = 0;
        foreach (MapEntry map in pack.Maps)
        {
            if (map.Offset < 0)
            {
                skipped.Add(new SkippedItem(map.Index, map.DisplayTitle, $"offset {map.Offset} is negative"));
                continue;
            }

            if (!map.Scale.HasFiniteRange(map.Cell, map.Signed))
            {
                skipped.Add(new SkippedItem(map.Index, map.DisplayTitle, "scale produces non-finite limits"));
                continue;
            }

            int? categoryOneBased = map.Folder is not null && categoryIndex.TryGetValue(map.Folder, out int idx)
                ? idx + 1
                : null;

            if (map.Shape == Shape.Scalar)
            {
                WriteConstant(sb, map, uid, categoryOneBased);
            }
            else
            {
                WriteTable(sb, map, uid, categoryOneBased, hasVerifyBin, verifyBin, notes, out EmittedAxisKind xKind, out EmittedAxisKind yKind);
                CountEmittedAxis(xKind, ref eepromAxes, ref labelAxes, ref indexAxes);
                if (map.Shape == Shape.Map)
                    CountEmittedAxis(yKind, ref eepromAxes, ref labelAxes, ref indexAxes);
            }

            mapsWritten++;
            uid++;

            if (sb.Length > limit)
                return WriteResult.Fail($"The XDF would exceed the maximum size of {limit} bytes.", skipped, notes);
        }

        sb.Append("</XDFFORMAT>\n");

        if (sb.Length > limit)
            return WriteResult.Fail($"The XDF would exceed the maximum size of {limit} bytes.", skipped, notes);

        byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());
        if (bytes.Length > limit)
            return WriteResult.Fail($"The XDF would exceed the maximum size of {limit} bytes.", skipped, notes);

        counts = new XdfWriteCounts(mapsWritten, eepromAxes, labelAxes, indexAxes);
        return WriteResult.Ok(bytes, skipped, notes);
    }

    private static void WriteHead(StringBuilder sb, MapEntry map, int? categoryOneBased)
    {
        string title = map.DisplayTitle;
        sb.Append("    <title>").Append(Escape(title)).Append("</title>\n");

        string description = !string.IsNullOrEmpty(map.Description)
            ? map.Description
            : (!string.IsNullOrEmpty(map.Id) && map.Id != title ? map.Id : string.Empty);

        sb.Append("    <description>").Append(Escape(description)).Append("</description>\n");

        if (categoryOneBased.HasValue)
        {
            sb.Append("    <CATEGORYMEM index=\"0\" category=\"")
                .Append(categoryOneBased.Value.ToString(CultureInfo.InvariantCulture))
                .Append("\" />\n");
        }
    }

    private static void WriteConstant(StringBuilder sb, MapEntry map, int uid, int? categoryOneBased)
    {
        sb.Append("  <XDFCONSTANT uniqueid=\"0x")
            .Append(uid.ToString("X", CultureInfo.InvariantCulture))
            .Append("\">\n");

        WriteHead(sb, map, categoryOneBased);

        uint flags = TypeFlags(map.Cell, map.Signed, columnMajor: false);
        sb.Append("    <EMBEDDEDDATA mmedtypeflags=\"0x")
            .Append(flags.ToString("X2", CultureInfo.InvariantCulture))
            .Append("\" mmedaddress=\"0x")
            .Append(map.Offset.ToString("X", CultureInfo.InvariantCulture))
            .Append("\" mmedelementsizebits=\"")
            .Append((map.Cell.ByteSize() * 8).ToString(CultureInfo.InvariantCulture))
            .Append("\" mmedrowcount=\"1\" mmedmajorstridebits=\"0\" mmedminorstridebits=\"0\" />\n");

        var (lo, hi) = EffectiveLimits(map);
        sb.Append("    <units>").Append(Escape(map.Unit)).Append("</units>\n");
        sb.Append("    <decimalpl>").Append(ClampDecimals(map.Decimals).ToString(CultureInfo.InvariantCulture)).Append("</decimalpl>\n");
        sb.Append("    <outputtype>").Append(map.DisplayRadix == 16 ? '3' : '1').Append("</outputtype>\n");
        sb.Append("    <datatype>0</datatype>\n");
        sb.Append("    <unittype>0</unittype>\n");
        sb.Append("    <DALINK index=\"0\" />\n");
        sb.Append("    <rangelow>").Append(FormatNumber(lo)).Append("</rangelow>\n");
        sb.Append("    <rangehigh>").Append(FormatNumber(hi)).Append("</rangehigh>\n");
        sb.Append("    ").Append(FormatMath(map.Scale)).Append('\n');
        sb.Append("  </XDFCONSTANT>\n");
    }

    private static void WriteTable(
        StringBuilder sb,
        MapEntry map,
        int uid,
        int? categoryOneBased,
        bool hasVerifyBin,
        ReadOnlySpan<byte> verifyBin,
        List<string> notes,
        out EmittedAxisKind xKind,
        out EmittedAxisKind yKind)
    {
        sb.Append("  <XDFTABLE uniqueid=\"0x")
            .Append(uid.ToString("X", CultureInfo.InvariantCulture))
            .Append("\" flags=\"0x0\">\n");

        WriteHead(sb, map, categoryOneBased);

        xKind = WriteAxis(sb, "x", map.X, map.Cols, map.DisplayTitle, hasVerifyBin, verifyBin, notes);
        yKind = WriteAxis(sb, "y", map.Y, map.Rows, map.DisplayTitle, hasVerifyBin, verifyBin, notes);

        sb.Append("    <XDFAXIS id=\"z\">\n");
        uint flags = TypeFlags(map.Cell, map.Signed, map.ColumnMajor);
        sb.Append("      <EMBEDDEDDATA mmedtypeflags=\"0x")
            .Append(flags.ToString("X2", CultureInfo.InvariantCulture))
            .Append("\" mmedaddress=\"0x")
            .Append(map.Offset.ToString("X", CultureInfo.InvariantCulture))
            .Append("\" mmedelementsizebits=\"")
            .Append((map.Cell.ByteSize() * 8).ToString(CultureInfo.InvariantCulture))
            .Append("\" mmedrowcount=\"")
            .Append(map.Rows.ToString(CultureInfo.InvariantCulture))
            .Append("\" mmedcolcount=\"")
            .Append(map.Cols.ToString(CultureInfo.InvariantCulture))
            .Append("\" mmedmajorstridebits=\"0\" mmedminorstridebits=\"0\" />\n");

        var (lo, hi) = EffectiveLimits(map);
        sb.Append("      <units>").Append(Escape(map.Unit)).Append("</units>\n");
        sb.Append("      <decimalpl>").Append(ClampDecimals(map.Decimals).ToString(CultureInfo.InvariantCulture)).Append("</decimalpl>\n");
        sb.Append("      <min>").Append(FormatNumber(lo)).Append("</min>\n");
        sb.Append("      <max>").Append(FormatNumber(hi)).Append("</max>\n");
        sb.Append("      <outputtype>").Append(map.DisplayRadix == 16 ? '3' : '1').Append("</outputtype>\n");
        sb.Append("      ").Append(FormatMath(map.Scale)).Append('\n');
        sb.Append("    </XDFAXIS>\n");
        sb.Append("  </XDFTABLE>\n");
    }

    private static EmittedAxisKind WriteAxis(
        StringBuilder sb,
        string axisId,
        Axis? axis,
        int expectedCount,
        string mapTitle,
        bool hasVerifyBin,
        ReadOnlySpan<byte> verifyBin,
        List<string> notes)
    {
        sb.Append("    <XDFAXIS id=\"").Append(axisId).Append("\" uniqueid=\"0x0\">\n");

        EmittedAxisKind emitted;
        switch (axis)
        {
            case DataAxis data:
                if (CanEmitInternalPureAxis(data, hasVerifyBin, verifyBin, out string[]? fallbackLabels, out string? fallbackReason))
                {
                    uint flags = TypeFlags(data.Cell, data.Signed, columnMajor: false);
                    sb.Append("      <EMBEDDEDDATA mmedtypeflags=\"0x")
                        .Append(flags.ToString("X2", CultureInfo.InvariantCulture))
                        .Append("\" mmedaddress=\"0x")
                        .Append(data.Offset.ToString("X", CultureInfo.InvariantCulture))
                        .Append("\" mmedelementsizebits=\"")
                        .Append((data.Cell.ByteSize() * 8).ToString(CultureInfo.InvariantCulture))
                        .Append("\" mmedcolcount=\"")
                        .Append(data.Count.ToString(CultureInfo.InvariantCulture))
                        .Append("\" mmedmajorstridebits=\"0\" mmedminorstridebits=\"0\" />\n");
                    sb.Append("      <units>").Append(Escape(data.Unit)).Append("</units>\n");
                    sb.Append("      <indexcount>").Append(data.Count.ToString(CultureInfo.InvariantCulture)).Append("</indexcount>\n");
                    sb.Append("      <decimalpl>").Append(ClampDecimals(data.Decimals).ToString(CultureInfo.InvariantCulture)).Append("</decimalpl>\n");
                    sb.Append("      <embedinfo type=\"1\" />\n");
                    sb.Append("      <datatype>0</datatype>\n");
                    sb.Append("      <unittype>0</unittype>\n");
                    sb.Append("      <DALINK index=\"0\" />\n");
                    sb.Append("      ").Append(FormatMath(data.Scale)).Append('\n');
                    emitted = EmittedAxisKind.Eeprom;
                }
                else if (fallbackLabels is not null)
                {
                    if (fallbackReason is not null)
                        notes.Add($"{mapTitle} axis {axisId}: {fallbackReason}; emitted as fixed labels.");
                    WriteLabelAxisBody(sb, fallbackLabels, data.Unit);
                    emitted = EmittedAxisKind.Label;
                }
                else
                {
                    if (fallbackReason is not null)
                        notes.Add($"{mapTitle} axis {axisId}: {fallbackReason}; emitted as plain index axis.");
                    WriteIndexAxisBody(sb, expectedCount, scale: null, unit: string.Empty, decimals: 0);
                    emitted = EmittedAxisKind.Index;
                }
                break;

            case LabelAxis labels:
                WriteLabelAxisBody(sb, labels.Labels, labels.Unit);
                emitted = EmittedAxisKind.Label;
                break;

            case IndexAxis index:
                WriteIndexAxisBody(sb, index.Count, index.Scale, index.Unit, index.Decimals);
                emitted = EmittedAxisKind.Index;
                break;

            default:
                WriteIndexAxisBody(sb, expectedCount, scale: null, unit: string.Empty, decimals: 0);
                emitted = EmittedAxisKind.Index;
                break;
        }

        sb.Append("    </XDFAXIS>\n");
        return emitted;
    }

    private static void CountEmittedAxis(EmittedAxisKind kind, ref int eepromAxes, ref int labelAxes, ref int indexAxes)
    {
        switch (kind)
        {
            case EmittedAxisKind.Eeprom:
                eepromAxes++;
                break;
            case EmittedAxisKind.Label:
                labelAxes++;
                break;
            default:
                indexAxes++;
                break;
        }
    }

    private static bool CanEmitInternalPureAxis(
        DataAxis axis,
        bool hasVerifyBin,
        ReadOnlySpan<byte> verifyBin,
        out string[]? fallbackLabels,
        out string? fallbackReason)
    {
        fallbackLabels = null;
        fallbackReason = null;

        if (axis.Offset < 0 || axis.Count <= 0 || !axis.Scale.HasFiniteRange(axis.Cell, axis.Signed))
        {
            fallbackReason = "axis has invalid offset, count, or non-finite scale";
            return false;
        }

        if (!hasVerifyBin)
        {
            if (axis.Reverse || axis.Reciprocal)
            {
                fallbackReason = axis.Reciprocal && axis.Reverse
                    ? "reversed reciprocal axis requires BIN data to evaluate"
                    : axis.Reciprocal
                        ? "reciprocal axis requires BIN data to evaluate"
                        : "reversed axis requires BIN data to evaluate";
                return false;
            }

            return true;
        }

        int step = axis.Cell.ByteSize();
        long end = axis.Offset + (long)axis.Count * step;
        if (end > verifyBin.Length)
        {
            fallbackReason = $"axis data at 0x{axis.Offset:X} lies outside the {verifyBin.Length}-byte BIN";
            return false;
        }

        var physical = new double[axis.Count];
        for (int i = 0; i < axis.Count; i++)
        {
            if (!axis.Cell.TryReadRaw(verifyBin, axis.Offset + i * step, axis.Signed, out double raw))
            {
                fallbackReason = "axis cell could not be read from BIN";
                return false;
            }

            double val = axis.Scale.ToPhysical(raw);
            if (axis.Reciprocal)
                val = val == 0.0 ? double.NaN : 1.0 / val;

            if (!double.IsFinite(val))
            {
                fallbackReason = "axis contains non-finite BIN value";
                return false;
            }

            physical[i] = val;
        }

        if (axis.Reverse || axis.Reciprocal)
        {
            if (axis.Reverse)
                Array.Reverse(physical);

            bool isFloat32 = axis.Cell.IsFloat();
            fallbackLabels = new string[axis.Count];
            for (int i = 0; i < axis.Count; i++)
                fallbackLabels[i] = FormatAxisLabel(physical[i], axis.Decimals, isFloat32);

            fallbackReason = axis.Reciprocal && axis.Reverse
                ? "reversed reciprocal axis"
                : axis.Reciprocal
                    ? "reciprocal axis"
                    : "reversed axis";
            return false;
        }

        return true;
    }

    private static void WriteLabelAxisBody(StringBuilder sb, IReadOnlyList<string> labels, string unit)
    {
        sb.Append("      <units>").Append(Escape(unit)).Append("</units>\n");
        sb.Append("      <indexcount>").Append(labels.Count.ToString(CultureInfo.InvariantCulture)).Append("</indexcount>\n");
        sb.Append("      <outputtype>4</outputtype>\n");
        sb.Append("      <datatype>0</datatype>\n");
        sb.Append("      <unittype>0</unittype>\n");
        sb.Append("      <DALINK index=\"0\" />\n");

        for (int i = 0; i < labels.Count; i++)
        {
            sb.Append("      <LABEL index=\"")
                .Append(i.ToString(CultureInfo.InvariantCulture))
                .Append("\" value=\"")
                .Append(Escape(labels[i]))
                .Append("\" />\n");
        }

        sb.Append("      <MATH equation=\"X\"><VAR id=\"X\" /></MATH>\n");
    }

    private static void WriteIndexAxisBody(
        StringBuilder sb,
        int count,
        LinearScale? scale,
        string unit,
        int decimals)
    {
        bool hasNonIdentityScale = scale.HasValue && scale.Value != LinearScale.Identity && scale.Value.IsFinite && scale.Value.Factor != 0.0;

        sb.Append("      <units>").Append(Escape(unit)).Append("</units>\n");
        sb.Append("      <indexcount>").Append(count.ToString(CultureInfo.InvariantCulture)).Append("</indexcount>\n");
        if (hasNonIdentityScale)
            sb.Append("      <decimalpl>").Append(ClampDecimals(decimals).ToString(CultureInfo.InvariantCulture)).Append("</decimalpl>\n");
        sb.Append("      <outputtype>4</outputtype>\n");
        sb.Append("      <datatype>0</datatype>\n");
        sb.Append("      <unittype>0</unittype>\n");
        sb.Append("      <DALINK index=\"0\" />\n");

        if (!hasNonIdentityScale)
        {
            for (int i = 0; i < count; i++)
            {
                string idx = i.ToString(CultureInfo.InvariantCulture);
                sb.Append("      <LABEL index=\"").Append(idx).Append("\" value=\"").Append(idx).Append("\" />\n");
            }
            sb.Append("      <MATH equation=\"X\"><VAR id=\"X\" /></MATH>\n");
        }
        else
        {
            sb.Append("      ").Append(FormatMath(scale!.Value)).Append('\n');
        }
    }

    private static (double Min, double Max) EffectiveLimits(MapEntry map)
    {
        if (map.Min is { } lo && map.Max is { } hi && double.IsFinite(lo) && double.IsFinite(hi) && lo <= hi)
            return (lo, hi);

        return map.Scale.Range(map.Cell, map.Signed);
    }

    private static uint TypeFlags(CellType cell, bool signed, bool columnMajor)
    {
        uint flags = 0;
        if (signed) flags |= 0x01;
        if (cell.IsLittleEndian()) flags |= 0x02;
        if (columnMajor) flags |= 0x04;
        if (cell.IsFloat()) flags |= 0x0001_0000;
        return flags;
    }

    private static int ClampDecimals(int decimals) => Math.Clamp(decimals, 0, 255);

    private static string FormatNumber(double value) =>
        value == 0.0 ? "0" : value.ToString(CultureInfo.InvariantCulture);

    // Preserves fractional breakpoints even when axis.Decimals is 0 (e.g., KP formats 1..7 or reciprocal axes).
    private static string FormatAxisLabel(double value, int decimals, bool isFloat32)
    {
        if (value == 0.0)
            return "0";

        int digits = Math.Max(6, Math.Clamp(decimals, 0, 12));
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

    private static string FormatEquation(LinearScale scale)
    {
        string product = scale.Factor == 1.0 ? "X" : $"{FormatNumber(scale.Factor)} * X";
        if (scale.Offset == 0.0)
            return product;

        return scale.Offset > 0.0
            ? $"{product} + {FormatNumber(scale.Offset)}"
            : $"{product} - {FormatNumber(-scale.Offset)}";
    }

    private static string FormatMath(LinearScale scale) =>
        $"<MATH equation=\"{Escape(FormatEquation(scale))}\"><VAR id=\"X\" /></MATH>";

    internal static string Escape(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var sb = new StringBuilder(text.Length);
        bool pendingCr = false;
        foreach (Rune rune in text.EnumerateRunes())
        {
            int v = rune.Value;
            if (pendingCr)
            {
                pendingCr = false;
                if (v != '\n')
                    sb.Append(' ');
            }

            switch (v)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\'': sb.Append("&apos;"); break;
                case '\n': sb.Append("&#10;"); break;
                case '\r': pendingCr = true; break;
                case '\t': sb.Append(' '); break;
                case 0xFFFE:
                case 0xFFFF: sb.Append("&#65533;"); break;
                default:
                    if (Rune.IsControl(rune))
                        break;
                    if (rune.IsAscii)
                        sb.Append((char)v);
                    else
                        sb.Append("&#").Append(v.ToString(CultureInfo.InvariantCulture)).Append(';');
                    break;
            }
        }

        if (pendingCr)
            sb.Append(' ');

        return sb.ToString();
    }
}
