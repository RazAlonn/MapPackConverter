using System.Buffers.Binary;
using System.Globalization;

namespace MapPackCore.Kp;

/// <summary>Writer and mandatory round-trip verifier for WinOLS format-292 (WinOLS 2.24) .kp map packs.</summary>
internal static class Kp292Writer
{
    private const int HeaderFixedEnd = 0x60;
    private const int HeaderBodyLen = 565;
    private const int TrailerLen = 8294;
    private const int MaxHeaderStringBytes = 65_536;
    private const uint NameTagWord = 0x93BC_9201;

    private const int OrgSingle = 2;
    private const int OrgOneD = 3;
    private const int OrgTwoD = 4;
    private const int OrgTwoDInv = 5;

    private const int DataOrgU8 = 1;
    private const int DataOrgFloatLo = 7;

    private const int DsOrdinal = 0;
    private const int DsEeprom = 1;
    private const int DsFreeEditable = 4;

    private const int RadixDec = 10;

    private static ReadOnlySpan<byte> EndTag => [0, 0, 0, 0, 0x99, 0x78, 0x00, 0x42, 0x02, 0x00, 0x00, 0x00];
    private static ReadOnlySpan<byte> EndSentinel => [0x33, 0x88, 0x72, 0x98];
    private static ReadOnlySpan<byte> FolderTail => [1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    public static KpWriteResult WriteVerified(MapPack pack, KpWriteOptions options)
    {
        if (pack is null)
            return KpWriteResult.Fail("Map pack cannot be null.");

        if (options is null || string.IsNullOrWhiteSpace(options.Title))
            return KpWriteResult.Fail("KP title cannot be empty.");

        string headerFilename = FormatHeaderFilename(options.Title);
        int headerFilenameBytes = KpContainer.EncodeCp1252(headerFilename, out _).Length;
        if (headerFilenameBytes > MaxHeaderStringBytes)
        {
            return KpWriteResult.Fail(
                $"KP title encodes to {headerFilenameBytes} CP-1252 bytes (including .kp extension), exceeding the {MaxHeaderStringBytes}-byte format-292 header limit.");
        }

        if (options.BinSize == 0)
            return KpWriteResult.Fail("BIN size cannot be zero.");

        if (options.BinSize > int.MaxValue)
            return KpWriteResult.Fail($"BIN size ({options.BinSize} bytes) exceeds the format-292 32-bit signed limit ({int.MaxValue} bytes).");

        if (options.VerifyBin is { } verifyMem && verifyMem.Length != (int)options.BinSize)
        {
            return KpWriteResult.Fail(
                $"Verification BIN length ({verifyMem.Length} bytes) does not match configured BIN size ({options.BinSize} bytes).");
        }

        Kp292PreparedPack prepared = Kp292Preparation.Prepare(pack, options);
        if (prepared.Kept.Count > Constants.MaxRecords)
            return KpWriteResult.Fail($"Map count ({prepared.Kept.Count}) exceeds the format-292 limit of {Constants.MaxRecords} maps.", prepared.Skipped);

        var stats = new WriteStats { ReplacedChars = prepared.ReplacedFolderChars };
        var notes = new List<string>();

        ByteBuf intern = BuildInternMapList(prepared.Kept, (int)options.BinSize, stats, notes);
        if (!KpContainer.TryBuildZipEntry(intern.AsSpan(), out byte[] zip, out string? zipError))
            return KpWriteResult.Fail(zipError!, prepared.Skipped, notes);

        ByteBuf file = AssembleContainer(headerFilename, (uint)prepared.Kept.Count, zip, prepared.Folders, stats);
        byte[] writtenBytes = file.ToArray();

        // Read back the generated KP to verify round-trip fidelity before returning.
        ReadOnlySpan<byte> verifyBinSpan = options.VerifyBin.HasValue
            ? options.VerifyBin.Value.Span
            : ReadOnlySpan<byte>.Empty;

        if (!Kp292Verifier.TryVerifyRoundTrip(prepared.Kept, writtenBytes, options.BinSize, options.VerifyBin.HasValue, verifyBinSpan, out string? verifyError))
            return KpWriteResult.Fail(verifyError!, prepared.Skipped, notes);

        return KpWriteResult.Ok(
            bytes: writtenBytes,
            mapsWritten: prepared.Kept.Count,
            freeEditableAxes: stats.FreeEditableAxes,
            ordinalFallbackAxes: stats.OrdinalFallbackAxes,
            replacedNonCp1252Chars: stats.ReplacedChars,
            skipped: prepared.Skipped,
            notes: notes);
    }

    internal static bool TryBuildFreeEditableBytes(LabelAxis axis, int expectedCount, out byte[] values)
    {
        values = [];
        if (axis.Labels.Count != expectedCount)
            return false;

        byte[] buf = new byte[expectedCount * 4];
        if (axis.NumericValues is { Count: int nvCount } && nvCount == expectedCount)
        {
            for (int i = 0; i < expectedCount; i++)
            {
                if (!TryDoubleToSingle(axis.NumericValues[i], out float f))
                    return false;
                BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(i * 4, 4), f);
            }

            values = buf;
            return true;
        }

        for (int i = 0; i < expectedCount; i++)
        {
            if (!double.TryParse(axis.Labels[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ||
                !TryDoubleToSingle(d, out float f))
            {
                return false;
            }

            BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(i * 4, 4), f);
        }

        values = buf;
        return true;
    }

    private static bool TryDoubleToSingle(double value, out float result)
    {
        if (!double.IsFinite(value))
        {
            result = 0;
            return false;
        }

        result = (float)value;
        // Reject overflow to +/-Infinity and underflow of a non-zero breakpoint to 0.
        return float.IsFinite(result) && (value == 0.0 || result != 0.0f);
    }

    private static ByteBuf BuildInternMapList(
        IReadOnlyList<Kp292PreparedMap> kept,
        int imageSize,
        WriteStats stats,
        List<string> notes)
    {
        var intern = new ByteBuf(kept.Count * 320 + 16);
        intern.WriteU8(0);
        intern.WriteU32((uint)kept.Count);

        foreach (Kp292PreparedMap item in kept)
            WriteMapRecord(intern, item, imageSize, stats, notes);

        return intern;
    }

    private static void WriteMapRecord(
        ByteBuf intern,
        Kp292PreparedMap item,
        int imageSize,
        WriteStats stats,
        List<string> notes)
    {
        MapEntry map = item.Map;
        int org;
        int kpCols;
        int kpRows;
        int storedCols;
        int storedRows;
        Axis? ax0;
        Axis? ax1;

        switch (map.Shape)
        {
            case Shape.Scalar:
                org = OrgSingle;
                kpCols = 1;
                kpRows = 1;
                storedCols = 1;
                storedRows = 1;
                ax0 = null;
                ax1 = null;
                break;

            case Shape.Curve:
                org = OrgOneD;
                kpCols = map.Cols;
                kpRows = 1;
                storedCols = map.Cols;
                storedRows = 1;
                ax0 = map.X;
                ax1 = null;
                if (map.Y is LabelAxis curveYLabels)
                {
                    string joined = string.Join(", ", curveYLabels.Labels.Select(l => $"\"{l}\""));
                    notes.Add($"{item.Label}: the one row's label [{joined}] is not kept (a format-292 curve has no row axis)");
                }
                break;

            case Shape.Map when map.ColumnMajor:
                // 2D inverse (column-major): contiguous inner axis is rows (Y), stored dims swapped.
                org = OrgTwoDInv;
                kpCols = map.Rows;
                kpRows = map.Cols;
                storedCols = map.Cols;
                storedRows = map.Rows;
                ax0 = map.Y;
                ax1 = map.X;
                break;

            default:
                org = OrgTwoD;
                kpCols = map.Cols;
                kpRows = map.Rows;
                storedCols = map.Cols;
                storedRows = map.Rows;
                ax0 = map.X;
                ax1 = map.Y;
                break;
        }

        KpContainer.TryCellToKp(map.Cell, out int dorg, out int width);
        uint startAddr = (uint)map.Offset;
        uint endAddr = startAddr + (uint)map.ByteSize;
        var ranges = BuildDisplayRanges(map.Cell, map.Signed, map.Min, map.Max, map.Scale);
        int decimals = Math.Clamp(map.Decimals, 0, 12);

        intern.WriteU8(0); // marked
        intern.WriteI32(-1); // link_id
        WriteStrNul(intern, item.KpComment, ref stats.ReplacedChars); // comment
        intern.WriteU8(0); // comment_flag
        WriteStrNul(intern, item.KpName, ref stats.ReplacedChars);
        intern.WriteI32(org);
        intern.WriteI32(2); // rwin (bars)
        intern.WriteI32(dorg);
        intern.WriteI32(width);
        intern.WriteI32(item.WrittenRadix);
        intern.WriteI32((int)item.FolderId);
        WriteStrNul(intern, item.KpId, ref stats.ReplacedChars);
        intern.WriteI32(0); // id_pad
        intern.WriteU8(0); // id_flag
        intern.WriteI32(0); // id_state
        for (int r = 0; r < 3; r++)
        {
            intern.WriteI64(ranges[r].Lo);
            intern.WriteI64(ranges[r].Hi);
        }
        intern.WriteU8(0); // reciprocal
        intern.WriteU8(map.Signed ? (byte)1 : (byte)0);
        intern.WriteU8(0); // difference
        intern.WriteU8(0); // percent
        intern.WriteI32(kpCols);
        intern.WriteI32(kpRows);
        intern.WriteI32(0); // cursor[0]
        intern.WriteI32(0); // cursor[1]
        intern.WriteI32(decimals);
        WriteStrNul(intern, string.Empty, ref stats.ReplacedChars); // value description
        WriteStrNul(intern, map.Unit, ref stats.ReplacedChars);
        intern.WriteF64(map.Scale.Factor);
        intern.WriteF64(map.Scale.Offset);
        intern.WriteU32(startAddr);
        intern.WriteU32(endAddr);
        intern.WriteI32(imageSize);
        intern.WriteI32(0);
        intern.WriteI32(0);
        intern.WriteU32(startAddr); // addr2
        intern.WriteI32(-1); // addr2_flags[0]
        intern.WriteI32(0); // addr2_flags[1]
        intern.WriteI32(imageSize); // addr2_image_size
        intern.WriteI32(0); // addr2_pad
        WriteAxis(intern, ax0, kpCols, item.Label, stats, notes);
        WriteAxis(intern, ax1, kpRows, item.Label, stats, notes);
        intern.WriteI32(0); // original
        intern.WriteI16(0); // y_pad
        intern.WriteI32(storedCols);
        intern.WriteI32(storedRows);
        intern.WriteI32(1); // view_mode (text)
        intern.WriteU8(1); // view_flags[0]
        intern.WriteU8(1); // view_flags[1]
        intern.WriteF64(1.0);
        intern.WriteF64(1.0);
        intern.WriteI32(-1); // view_2d_ref
        intern.WriteU8(1); // view_flag
        intern.WriteF64(300.0);
        intern.WriteF64(1.0);
        intern.WriteF64(0.0); // view_scale
        intern.WriteI32(-1); // view_scale_ref
        intern.WriteF64(0.0); // view_offset
        intern.WriteU8(1); // term2[0]
        intern.WriteU8(1); // term2[1]
        intern.WriteU8(1); // term2[2]
    }

    private static ByteBuf AssembleContainer(
        string headerFilename,
        uint mapCount,
        byte[] zip,
        IReadOnlyList<Kp292FolderEntry> folders,
        WriteStats stats)
    {
        int initialCapacity = (int)Math.Min((long)zip.Length + 16_384, Array.MaxLength);
        var file = new ByteBuf(initialCapacity);

        // Fixed header 0x00..0x60.
        file.WriteU32((uint)KpContainer.Magic.Length);
        file.WriteBytes(KpContainer.Magic);
        file.WriteU8(0);
        file.WriteU32(KpContainer.Version292);
        int sizePos = file.Length;
        file.WriteU32(0); // patched after assembly
        file.WriteZeros(HeaderFixedEnd - file.Length);

        WriteStrNul(file, headerFilename, ref stats.ReplacedChars);
        WriteStrNul(file, "OLS 5.0 (Windows)", ref stats.ReplacedChars);
        file.WriteBytes(BuildHeaderBody(mapCount));

        int endOffPos = file.Length;
        file.WriteU32(0); // patched after assembly
        file.WriteBytes(EndTag);

        // Project name & version.
        WriteStrNul(file, "Original", ref stats.ReplacedChars);
        WriteNameTagBlock(file);
        WriteStrNul(file, "Version 1", ref stats.ReplacedChars);
        WriteNameTagBlock(file);

        // ZIP block.
        file.WriteBytes(KpContainer.PackMark);
        file.WriteU8(KpContainer.PackFlag);
        file.WriteU32((uint)zip.Length);
        file.WriteBytes(zip);

        // Folder table.
        file.WriteU32(KpContainer.FolderMark);
        file.WriteU32(0);
        file.WriteU32(KpContainer.FolderMark);
        file.WriteU32((uint)folders.Count);
        foreach (Kp292FolderEntry folder in folders)
        {
            file.WriteU32(folder.Id);
            file.WriteU32(folder.BuiltIn);
            WriteStrNul(file, folder.Name, ref stats.ReplacedChars);
            file.WriteBytes(FolderTail);
        }

        // Clean WinOLS 2.24 trailer + 4-byte end sentinel.
        file.WriteBytes(BuildTrailer());
        uint endOffset = (uint)file.Length;
        file.WriteBytes(EndSentinel);

        file.PatchU32(sizePos, (uint)file.Length);
        file.PatchU32(endOffPos, endOffset);

        return file;
    }

    private static string FormatHeaderFilename(string title) =>
        title.EndsWith(".kp", StringComparison.OrdinalIgnoreCase)
            ? title
            : $"{title}.kp";

    internal static (long Lo, long Hi)[] BuildDisplayRanges(
        CellType cell,
        bool signed,
        double? min,
        double? max,
        LinearScale scale)
    {
        (long Lo, long Hi)[] ranges = signed
            ? [(-128L, 127L), (-32_768L, 32_767L), (-2_147_483_648L, 2_147_483_647L)]
            : [(0L, 255L), (0L, 65_535L), (0L, 4_294_967_295L)];

        if (min is double loP && max is double hiP &&
            double.IsFinite(loP) && double.IsFinite(hiP) &&
            scale.IsFinite && scale.Factor != 0.0)
        {
            double r1 = (loP - scale.Offset) / scale.Factor;
            double r2 = (hiP - scale.Offset) / scale.Factor;
            if (!double.IsNaN(r1) && !double.IsNaN(r2))
            {
                double rawLo = r1 <= r2 ? r1 : r2;
                double rawHi = r1 <= r2 ? r2 : r1;
                var (defLo, defHi) = cell.RawRange(signed);
                double clampLo = Math.Max(defLo, -2_147_483_648.0);
                double clampHi = Math.Min(defHi, 4_294_967_295.0);
                double clampedLo = Math.Clamp(rawLo, clampLo, clampHi);
                double clampedHi = Math.Clamp(rawHi, clampLo, clampHi);

                int slot = cell.ByteSize() switch
                {
                    1 => 0,
                    2 => 1,
                    _ => 2,
                };

                ranges[slot] = (
                    (long)Math.Round(clampedLo, MidpointRounding.AwayFromZero),
                    (long)Math.Round(clampedHi, MidpointRounding.AwayFromZero));
            }
        }

        return ranges;
    }

    private static void WriteAxisRecord(
        ByteBuf buf,
        string name,
        string unit,
        double factor,
        double offset,
        int source,
        uint addr,
        int dorg,
        int width,
        int precision,
        byte signed,
        ReadOnlySpan<byte> values,
        ref int replacedChars)
    {
        WriteStrNul(buf, name, ref replacedChars);
        WriteStrNul(buf, unit, ref replacedChars);
        buf.WriteF64(factor);
        buf.WriteF64(offset);
        buf.WriteI32(source);
        buf.WriteU32(addr);
        buf.WriteI32(dorg);
        buf.WriteI32(width);
        buf.WriteI32(RadixDec);
        buf.WriteU8(0); // backwards
        buf.WriteU8(0); // reciprocal
        buf.WriteF64(0.0); // secondary double
        buf.WriteI32(0); // skip_bytes
        buf.WriteI32(precision);
        buf.WriteU8(signed);
        buf.WriteI32(values.Length);
        buf.WriteBytes(values);
        buf.WriteI32(0); // data_header
        buf.WriteI32(-1); // signature_byte
    }

    private static void WriteAxis(
        ByteBuf buf,
        Axis? axis,
        int count,
        string mapLabel,
        WriteStats stats,
        List<string> notes)
    {
        switch (axis)
        {
            case null:
                WriteAxisRecord(buf, "-", "-", 1.0, 0.0, DsOrdinal, 0u, DataOrgU8, 1, 0, 0, [], ref stats.ReplacedChars);
                break;

            case DataAxis da:
                KpContainer.TryCellToKp(da.Cell, out int dorg, out int width);
                WriteAxisRecord(
                    buf,
                    da.Name,
                    da.Unit,
                    da.Scale.Factor,
                    da.Scale.Offset,
                    DsEeprom,
                    (uint)da.Offset,
                    dorg,
                    width,
                    Math.Clamp(da.Decimals, 0, 12),
                    da.Signed ? (byte)1 : (byte)0,
                    [],
                    ref stats.ReplacedChars);
                break;

            case LabelAxis la:
                if (TryBuildFreeEditableBytes(la, count, out byte[] vals))
                {
                    stats.FreeEditableAxes++;
                    WriteAxisRecord(buf, la.Name, la.Unit, 1.0, 0.0, DsFreeEditable, 0u, DataOrgFloatLo, 4, 3, 0, vals, ref stats.ReplacedChars);
                }
                else
                {
                    stats.OrdinalFallbackAxes++;
                    notes.Add($"{mapLabel}: non-numeric label axis written as ordinal (0..N-1)");
                    WriteAxisRecord(buf, la.Name, la.Unit, 1.0, 0.0, DsOrdinal, 0u, DataOrgU8, 1, 0, 0, [], ref stats.ReplacedChars);
                }
                break;

            case IndexAxis ia:
                if (ia.Scale is { } s && (!KpContainer.IsClose(s.Factor, 1.0) || s.Offset != 0.0))
                    notes.Add($"{mapLabel}: scaled index axis written as plain ordinal (0..N-1)");
                WriteAxisRecord(buf, ia.Name, "-", 1.0, 0.0, DsOrdinal, 0u, DataOrgU8, 1, 0, 0, [], ref stats.ReplacedChars);
                break;
        }
    }

    private static void WriteStrNul(ByteBuf buf, string text, ref int replacedChars)
    {
        byte[] encoded = KpContainer.EncodeCp1252(text, out int rep);
        replacedChars += rep;
        buf.WriteI32(encoded.Length);
        if (encoded.Length > 0)
        {
            buf.WriteBytes(encoded);
            buf.WriteU8(0);
        }
    }

    private static void WriteNameTagBlock(ByteBuf buf)
    {
        buf.WriteU32(0);
        buf.WriteU32(NameTagWord);
        buf.WriteU32(0);
        buf.WriteU32(0);
        buf.WriteU32(0);
    }

    /// <summary>Builds the clean 565-byte format-292 header body with zero uninitialized memory.</summary>
    private static byte[] BuildHeaderBody(uint mapCount)
    {
        byte[] b = new byte[HeaderBodyLen];
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x004, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x008, 4), 0x31u);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x01A, 4), 2u);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(0x01E, 4), -1);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x02A, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x0BA, 4), mapCount);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(0x0C5, 4), -1);
        b[0x0CA] = 5;
        // "Passenger car" (13 + 5 = 18 bytes at 0x0E2..0x0F4), "Engine" (6 + 5 = 11 bytes at 0x0F4..0x0FF).
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x0E2, 4), 13u);
        "Passenger car\0"u8.CopyTo(b.AsSpan(0x0E6, 14));
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x0F4, 4), 6u);
        "Engine\0"u8.CopyTo(b.AsSpan(0x0F8, 7));
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(0x127, 4), -1);
        // "Binary data" (11 + 5 = 16 bytes at 0x15C..0x16C).
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x15C, 4), 11u);
        "Binary data\0"u8.CopyTo(b.AsSpan(0x160, 12));
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x178, 4), 1u);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(0x188, 4), -99);
        for (ushort i = 0; i < 20; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0x195 + i * 2, 2), i);
        for (ushort i = 0; i < 16; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0x1BD + i * 2, 2), i);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(0x225, 4), -1);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x229, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x231, 4), 1u);
        return b;
    }

    /// <summary>Builds the clean 8,294-byte WinOLS 2.24 post-folder trailer with standard constant markers.</summary>
    private static byte[] BuildTrailer()
    {
        byte[] t = new byte[TrailerLen];
        for (ushort i = 0; i < 20; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(t.AsSpan(1 + i * 2, 2), i);
        for (ushort i = 0; i < 16; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(t.AsSpan(0x29 + i * 2, 2), i);

        t.AsSpan(0x091, 4).Fill(0xFF);
        ((ReadOnlySpan<byte>)[0x32, 0x42, 0x76, 0x89, 0xF7, 0xFC, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]).CopyTo(t.AsSpan(0x0B7));
        ((ReadOnlySpan<byte>)[0xC3, 0x36, 0xAB, 0x83, 0x01, 0x90, 0x8A, 0xAB, 0x88]).CopyTo(t.AsSpan(0x0E3));
        ((ReadOnlySpan<byte>)[0x01, 0, 0, 0, 0, 0x02, 0, 0, 0, 0x01, 0x63, 0xAB, 0x67, 0x83]).CopyTo(t.AsSpan(0x0F0));
        ((ReadOnlySpan<byte>)
        [
            0x01, 0, 0, 0, 0, 0x02, 0, 0, 0, 0x24, 0x31, 0x36, 0x08, 0, 0, 0, 0, 0x02, 0, 0, 0, 0x24, 0x31, 0x36, 0x08,
            0, 0, 0, 0, 0x45, 0x72, 0x7E, 0x01, 0xBC, 0x1C, 0x84, 0xB3,
        ]).CopyTo(t.AsSpan(0x10A));
        ((ReadOnlySpan<byte>)
        [
            0xAB, 0x7C, 0x88, 0x09, 0, 0, 0, 0, 0x01, 0, 0, 0, 0x02, 0, 0, 0, 0xAB, 0x78, 0x56, 0x34, 0, 0, 0, 0, 0x8A,
            0x01, 0x23, 0xCD, 0x20,
        ]).CopyTo(t.AsSpan(0x137));
        ((ReadOnlySpan<byte>)[0xBC, 0x32, 0x16, 0x92]).CopyTo(t.AsSpan(0x16F));
        ((ReadOnlySpan<byte>)[0xAA, 0xBC, 0x88, 0x77]).CopyTo(t.AsSpan(0x17B));
        ((ReadOnlySpan<byte>)[0x89, 0x21, 0x77, 0x66]).CopyTo(t.AsSpan(0x183));
        ((ReadOnlySpan<byte>)[0xA9, 0x21, 0x75, 0x32, 0x01, 0, 0, 0, 0, 0, 0, 0, 0x83, 0x12, 0x27, 0x88]).CopyTo(t.AsSpan(0x18F));
        ((ReadOnlySpan<byte>)[0x01, 0x01]).CopyTo(t.AsSpan(0x1B8));
        ((ReadOnlySpan<byte>)[0x84, 0x0C, 0x00, 0x00, 0x64, 0x00, 0x00, 0x00]).CopyTo(t.AsSpan(0x1D7));
        t.AsSpan(0xE63, 12).Fill(0xFF);
        ((ReadOnlySpan<byte>)[0x01, 0x44, 0xBC, 0x3A, 0x12, 0x01, 0x01]).CopyTo(t.AsSpan(0xE6F));
        return t;
    }

    private sealed class WriteStats
    {
        public int FreeEditableAxes;
        public int OrdinalFallbackAxes;
        public int ReplacedChars;
    }
}
