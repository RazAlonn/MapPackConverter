using System.Buffers.Binary;
using System.Globalization;

namespace MapPackCore.Kp;

/// <summary>Writer and mandatory round-trip verifier for WinOLS format-292 (WinOLS 2.24) .kp map packs.</summary>
internal static class Kp292Writer
{
    private const int HeaderFixedEnd = 0x60;
    private const int HeaderBodyLen = 565;
    private const int TrailerLen = 8294;
    private const uint NameTagWord = 0x93BC_9201;

    private const uint BuiltInMyMaps = 9000;
    private const uint BuiltInHexdump = 9001;
    private const uint FolderIdMyMaps = 0;
    private const uint FolderIdHexdump = 1;
    private const uint FirstUserFolderId = 10;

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

        if (options.BinSize == 0)
            return KpWriteResult.Fail("BIN size cannot be zero.");

        if (options.BinSize > int.MaxValue)
            return KpWriteResult.Fail($"BIN size ({options.BinSize} bytes) exceeds the format-292 32-bit signed limit ({int.MaxValue} bytes).");

        if (options.VerifyBin is { } verifyMem && verifyMem.Length != (int)options.BinSize)
        {
            return KpWriteResult.Fail(
                $"Verification BIN length ({verifyMem.Length} bytes) does not match configured BIN size ({options.BinSize} bytes).");
        }

        int imageSize = (int)options.BinSize;

        // Validate maps, apply naming, and collect deduplicated user folders in deterministic sorted order.
        var kept = new List<PreparedMap>(pack.Maps.Count);
        var skipped = new List<SkippedItem>();
        var folderNames = new SortedSet<string>(StringComparer.Ordinal);
        var rawFoldersSeen = new HashSet<string>(StringComparer.Ordinal);
        var stats = new WriteStats();

        foreach (MapEntry map in pack.Maps)
        {
            if (!TryValidateMap(map, options.BinSize, out string? reason))
            {
                skipped.Add(new SkippedItem(map.Index, map.DisplayTitle, reason!));
                continue;
            }

            // Row-major and column-major layouts are identical for 1x1 and 1xN; format 292 always reads them back as row-major.
            MapEntry normalizedMap = map.Shape is Shape.Scalar or Shape.Curve && map.ColumnMajor
                ? map with { ColumnMajor = false }
                : map;

            var (kpName, kpId, kpComment) = ApplyNaming(normalizedMap, options.Naming, pack.SourceFormat);
            int writtenRadix = normalizedMap.DisplayRadix is 10 or 16 or 2 ? normalizedMap.DisplayRadix : RadixDec;
            string? writtenFolder = null;
            if (!string.IsNullOrEmpty(normalizedMap.Folder))
            {
                byte[] encodedFolder = KpContainer.EncodeCp1252(normalizedMap.Folder, out int folderReplaced);
                writtenFolder = KpContainer.DecodeCp1252(encodedFolder);
                if (rawFoldersSeen.Add(normalizedMap.Folder))
                    stats.ReplacedChars += folderReplaced;
                folderNames.Add(writtenFolder);
            }

            kept.Add(new PreparedMap(
                Map: normalizedMap,
                KpName: kpName,
                KpId: kpId,
                KpComment: kpComment,
                WrittenName: KpContainer.SanitizeCp1252(kpName),
                WrittenId: KpContainer.SanitizeCp1252(kpId),
                WrittenComment: KpContainer.SanitizeCp1252(kpComment),
                WrittenRadix: writtenRadix,
                WrittenFolder: writtenFolder,
                WrittenUnit: KpContainer.SanitizeCp1252(normalizedMap.Unit),
                Label: !string.IsNullOrWhiteSpace(kpName) ? kpName : (!string.IsNullOrWhiteSpace(kpId) ? kpId : $"Map {normalizedMap.Index + 1}")));
        }

        if (kept.Count > Constants.MaxRecords)
            return KpWriteResult.Fail($"Map count ({kept.Count}) exceeds the format-292 limit of {Constants.MaxRecords} maps.", skipped);

        var folderIdMap = new Dictionary<string, uint>(folderNames.Count, StringComparer.Ordinal);
        var folders = new List<(uint Id, uint BuiltIn, string Name)>(folderNames.Count + 2)
        {
            (FolderIdHexdump, BuiltInHexdump, "Hexdump"),
            (FolderIdMyMaps, BuiltInMyMaps, "My maps"),
        };

        uint nextFolderId = FirstUserFolderId;
        foreach (string name in folderNames)
        {
            folderIdMap[name] = nextFolderId;
            folders.Add((nextFolderId, 0u, name));
            nextFolderId++;
        }

        // Build unpacked "intern" map list.
        var intern = new ByteBuf(kept.Count * 320 + 16);
        intern.WriteU8(0);
        intern.WriteU32((uint)kept.Count);

        var notes = new List<string>();

        foreach (PreparedMap item in kept)
        {
            MapEntry map = item.Map;
            uint folderId = item.WrittenFolder is not null && folderIdMap.TryGetValue(item.WrittenFolder, out uint fid)
                ? fid
                : FolderIdMyMaps;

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
            intern.WriteI32((int)folderId);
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

        if (!KpContainer.TryBuildZipEntry(intern.AsSpan(), out byte[] zip, out string? zipError))
            return KpWriteResult.Fail(zipError!, skipped, notes);

        // Assemble container.
        var file = new ByteBuf(zip.Length + 16_384);

        // Fixed header 0x00..0x60.
        file.WriteU32((uint)KpContainer.Magic.Length);
        file.WriteBytes(KpContainer.Magic);
        file.WriteU8(0);
        file.WriteU32(KpContainer.Version292);
        int sizePos = file.Length;
        file.WriteU32(0); // patched after assembly
        file.WriteZeros(HeaderFixedEnd - file.Length);

        string filename = options.Title.EndsWith(".kp", StringComparison.OrdinalIgnoreCase)
            ? options.Title
            : $"{options.Title}.kp";
        WriteStrNul(file, filename, ref stats.ReplacedChars);
        WriteStrNul(file, "OLS 5.0 (Windows)", ref stats.ReplacedChars);
        file.WriteBytes(BuildHeaderBody((uint)kept.Count));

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
        foreach (var (fid, builtIn, name) in folders)
        {
            file.WriteU32(fid);
            file.WriteU32(builtIn);
            WriteStrNul(file, name, ref stats.ReplacedChars);
            file.WriteBytes(FolderTail);
        }

        // Clean WinOLS 2.24 trailer + 4-byte end sentinel.
        file.WriteBytes(BuildTrailer());
        uint endOffset = (uint)file.Length;
        file.WriteBytes(EndSentinel);

        if ((long)file.Length > uint.MaxValue)
            return KpWriteResult.Fail("KP file exceeds 32-bit size limit.", skipped, notes);

        file.PatchU32(sizePos, (uint)file.Length);
        file.PatchU32(endOffPos, endOffset);

        byte[] writtenBytes = file.ToArray();

        // Read back the generated KP to verify round-trip fidelity before returning.
        ReadOnlySpan<byte> verifyBinSpan = options.VerifyBin.HasValue
            ? options.VerifyBin.Value.Span
            : ReadOnlySpan<byte>.Empty;

        if (!TryVerifyRoundTrip(kept, writtenBytes, options.BinSize, options.VerifyBin.HasValue, verifyBinSpan, out string? verifyError))
            return KpWriteResult.Fail(verifyError!, skipped, notes);

        return KpWriteResult.Ok(
            bytes: writtenBytes,
            mapsWritten: kept.Count,
            freeEditableAxes: stats.FreeEditableAxes,
            ordinalFallbackAxes: stats.OrdinalFallbackAxes,
            replacedNonCp1252Chars: stats.ReplacedChars,
            skipped: skipped,
            notes: notes);
    }

    private static (string KpName, string KpId, string KpComment) ApplyNaming(
        MapEntry map,
        KpNaming naming,
        MapFormat sourceFormat)
    {
        // KP sources keep Id and Comment (Description) as separate fields; preserve both under AsIs.
        if (sourceFormat == MapFormat.Kp && naming == KpNaming.AsIs)
            return (map.Name, map.Id ?? string.Empty, map.Description);

        string secondary = !string.IsNullOrEmpty(map.Id) ? map.Id : map.Description;
        string comment = !string.IsNullOrEmpty(map.Id) ? map.Description : string.Empty;
        return naming switch
        {
            KpNaming.AsIs => (map.Name, secondary, comment),
            KpNaming.SwapIfIdPresent => !string.IsNullOrWhiteSpace(secondary)
                ? (secondary, map.Name, comment)
                : (map.Name, secondary, comment),
            KpNaming.DescriptionAsName => ApplyDescriptionAsName(map),
            _ => (map.Name, secondary, comment),
        };
    }

    private static (string KpName, string KpId, string KpComment) ApplyDescriptionAsName(MapEntry map)
    {
        string description = !string.IsNullOrWhiteSpace(map.Description)
            ? map.Description
            : (map.Id ?? string.Empty);
        string symbol = map.Name;
        string kpName = !string.IsNullOrWhiteSpace(description) ? description : symbol;
        return (kpName, symbol, string.Empty);
    }

    private static bool TryValidateMap(MapEntry map, uint binSize, out string? reason)
    {
        if (map.Rows <= 0 || map.Cols <= 0)
        {
            reason = $"empty map ({map.Rows} x {map.Cols})";
            return false;
        }

        if (map.Rows > Constants.MaxAxisPoints || map.Cols > Constants.MaxAxisPoints)
        {
            reason = $"axis over {Constants.MaxAxisPoints} points ({map.Rows} x {map.Cols})";
            return false;
        }

        if (!KpContainer.TryCellToKp(map.Cell, out _, out _))
        {
            reason = $"unsupported cell type ({map.Cell})";
            return false;
        }

        if (!map.Scale.IsFinite || map.Scale.Factor == 0.0)
        {
            reason = "non-finite or zero scale factor";
            return false;
        }

        if (!map.Scale.HasFiniteRange(map.Cell, map.Signed))
        {
            reason = "scale range overflows f64";
            return false;
        }

        if (map.Offset < 0)
        {
            reason = $"negative offset ({map.Offset})";
            return false;
        }

        switch (map.Shape)
        {
            case Shape.Scalar when map.Rows != 1 || map.Cols != 1:
                reason = $"single value with {map.Rows} x {map.Cols} cells";
                return false;

            case Shape.Scalar when map.X is DataAxis or LabelAxis || map.Y is DataAxis or LabelAxis:
                reason = "single value with an axis: a format-292 single value has no axes";
                return false;

            case Shape.Curve when map.Rows != 1:
                reason = $"curve with {map.Rows} rows";
                return false;

            case Shape.Curve when map.Y is DataAxis:
                reason = "one-row map with a row axis stored in the BIN: a format-292 curve has no row axis";
                return false;

            case Shape.Map when map.Rows == 1 && !map.ColumnMajor && map.Y is not DataAxis:
                reason = "one-row table without a row axis stored in the BIN: format 292 reads it back as a curve";
                return false;
        }

        ulong byteSize = (ulong)map.Rows * (ulong)map.Cols * (ulong)map.Cell.ByteSize();
        if (!KpContainer.FitsBin((uint)map.Offset, byteSize, binSize))
        {
            reason = $"data 0x{map.Offset:X}..0x{(ulong)map.Offset + byteSize:X} lies outside {binSize}-byte BIN";
            return false;
        }

        if (!TryValidateAxis("X", map.X, map.Cols, binSize, out reason) ||
            !TryValidateAxis("Y", map.Y, map.Rows, binSize, out reason))
        {
            return false;
        }

        reason = null;
        return true;
    }

    private static bool TryValidateAxis(string label, Axis? axis, int expectedCount, uint binSize, out string? reason)
    {
        if (axis is null)
        {
            reason = null;
            return true;
        }

        if (axis.Count != expectedCount)
        {
            reason = $"{label} axis count {axis.Count} != {expectedCount}";
            return false;
        }

        if (axis is DataAxis da)
        {
            if (!KpContainer.TryCellToKp(da.Cell, out _, out _))
            {
                reason = $"{label} axis has unsupported cell type ({da.Cell})";
                return false;
            }

            if (da.Reverse)
            {
                reason = $"{label} axis stored backwards is not supported in format 292";
                return false;
            }

            if (da.Reciprocal)
            {
                reason = $"{label} axis shown as 1/x is not supported in format 292";
                return false;
            }

            if (da.Offset < 0)
            {
                reason = $"{label} axis has negative offset ({da.Offset})";
                return false;
            }

            if (!da.Scale.IsFinite || da.Scale.Factor == 0.0 || !da.Scale.HasFiniteRange(da.Cell, da.Signed))
            {
                reason = $"{label} axis has unusable scale";
                return false;
            }

            ulong axBytes = (ulong)da.Count * (ulong)da.Cell.ByteSize();
            if (!KpContainer.FitsBin((uint)da.Offset, axBytes, binSize))
            {
                reason = $"{label} axis 0x{da.Offset:X} ({axBytes} bytes) lies outside BIN";
                return false;
            }
        }

        reason = null;
        return true;
    }

    private static (long Lo, long Hi)[] BuildDisplayRanges(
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
            double r1 = Math.Round((loP - scale.Offset) / scale.Factor, MidpointRounding.AwayFromZero);
            double r2 = Math.Round((hiP - scale.Offset) / scale.Factor, MidpointRounding.AwayFromZero);
            if (double.IsFinite(r1) && double.IsFinite(r2))
            {
                double rawLo = r1 <= r2 ? r1 : r2;
                double rawHi = r1 <= r2 ? r2 : r1;
                var (defLo, defHi) = cell.RawRange(signed);
                double clampedLo = Math.Clamp(rawLo, defLo, defHi);
                double clampedHi = Math.Clamp(rawHi, defLo, defHi);

                int slot = cell.ByteSize() switch
                {
                    1 => 0,
                    2 => 1,
                    _ => 2,
                };

                if (TryDoubleToRangeInt64(clampedLo, out long a) &&
                    TryDoubleToRangeInt64(clampedHi, out long b))
                {
                    ranges[slot] = (a, b);
                }
            }
        }

        return ranges;
    }

    private static bool TryDoubleToRangeInt64(double v, out long result)
    {
        if (!double.IsFinite(v) || v < -2_147_483_648.0 || v > 4_294_967_295.0)
        {
            result = 0;
            return false;
        }

        result = (long)Math.Round(v, MidpointRounding.AwayFromZero);
        return true;
    }

    private static bool TryBuildFreeEditableBytes(LabelAxis axis, int expectedCount, out byte[] values)
    {
        values = [];
        if (axis.Labels.Count != expectedCount)
            return false;

        byte[] buf = new byte[expectedCount * 4];
        if (axis.NumericValues is { Count: int nvCount } && nvCount == expectedCount)
        {
            for (int i = 0; i < expectedCount; i++)
            {
                double d = axis.NumericValues[i];
                if (!double.IsFinite(d))
                    return false;
                float f = (float)d;
                if (!float.IsFinite(f))
                    return false;
                BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(i * 4, 4), f);
            }

            values = buf;
            return true;
        }

        for (int i = 0; i < expectedCount; i++)
        {
            if (!double.TryParse(axis.Labels[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ||
                !double.IsFinite(d))
            {
                return false;
            }

            float f = (float)d;
            if (!float.IsFinite(f))
                return false;

            BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(i * 4, 4), f);
        }

        values = buf;
        return true;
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

    // Read-back verification

    private static bool TryVerifyRoundTrip(
        List<PreparedMap> expected,
        byte[] kpBytes,
        uint binSize,
        bool hasVerifyBin,
        ReadOnlySpan<byte> verifyBin,
        out string? error)
    {
        ReadResult readBack = KpCodec.Read(kpBytes, (int)binSize);
        if (!readBack.IsSuccess || readBack.Pack is null)
        {
            error = $"Round-trip read failed: {readBack.Error}";
            return false;
        }

        if (readBack.Skipped.Count > 0)
        {
            SkippedItem first = readBack.Skipped[0];
            error = $"Round-trip skipped {readBack.Skipped.Count} maps (first: \"{first.Name}\": {first.Reason}).";
            return false;
        }

        if (readBack.Pack.Maps.Count != expected.Count)
        {
            error = $"Round-trip map count mismatch: wrote {expected.Count}, read {readBack.Pack.Maps.Count}.";
            return false;
        }

        for (int i = 0; i < expected.Count; i++)
        {
            PreparedMap want = expected[i];
            MapEntry wantMap = want.Map;
            MapEntry got = readBack.Pack.Maps[i];

            bool sameMeta =
                string.Equals(want.WrittenName, got.Name, StringComparison.Ordinal) &&
                string.Equals(want.WrittenId, got.Id ?? string.Empty, StringComparison.Ordinal) &&
                string.Equals(want.WrittenComment, got.Description, StringComparison.Ordinal) &&
                string.Equals(want.WrittenFolder, got.Folder, StringComparison.Ordinal) &&
                string.Equals(want.WrittenUnit, got.Unit, StringComparison.Ordinal) &&
                Math.Clamp(wantMap.Decimals, 0, 12) == got.Decimals &&
                want.WrittenRadix == got.DisplayRadix &&
                wantMap.Shape == got.Shape &&
                wantMap.Rows == got.Rows &&
                wantMap.Cols == got.Cols &&
                wantMap.ColumnMajor == got.ColumnMajor &&
                wantMap.Offset == got.Offset &&
                wantMap.Cell == got.Cell &&
                wantMap.Signed == got.Signed &&
                BitConverter.DoubleToInt64Bits(wantMap.Scale.Factor) == BitConverter.DoubleToInt64Bits(got.Scale.Factor) &&
                BitConverter.DoubleToInt64Bits(wantMap.Scale.Offset) == BitConverter.DoubleToInt64Bits(got.Scale.Offset);

            if (!sameMeta)
            {
                error = $"Round-trip metadata mismatch on map \"{want.Label}\".";
                return false;
            }

            if (!TryVerifyAxisEq(want.Label, "X", wantMap.X, got.X, wantMap.Cols, isCurveY: false, hasVerifyBin, verifyBin, out error) ||
                !TryVerifyAxisEq(want.Label, "Y", wantMap.Y, got.Y, wantMap.Rows, isCurveY: wantMap.Shape == Shape.Curve, hasVerifyBin, verifyBin, out error))
            {
                return false;
            }

            if (hasVerifyBin)
            {
                double[]? wantVals = wantMap.TryReadPhysicalValues(verifyBin);
                double[]? gotVals = got.TryReadPhysicalValues(verifyBin);
                if (wantVals is null || gotVals is null)
                {
                    error = $"Round-trip BIN decode failed on map \"{want.Label}\".";
                    return false;
                }

                if (wantVals.Length != gotVals.Length)
                {
                    error = $"Round-trip BIN cell count differs on map \"{want.Label}\".";
                    return false;
                }

                for (int c = 0; c < wantVals.Length; c++)
                {
                    if (BitConverter.DoubleToInt64Bits(wantVals[c]) != BitConverter.DoubleToInt64Bits(gotVals[c]))
                    {
                        error = $"Round-trip BIN cell value differs at cell {c} on map \"{want.Label}\".";
                        return false;
                    }
                }
            }
        }

        error = null;
        return true;
    }

    private static bool TryVerifyAxisEq(
        string mapLabel,
        string side,
        Axis? want,
        Axis? got,
        int expectedCount,
        bool isCurveY,
        bool hasVerifyBin,
        ReadOnlySpan<byte> verifyBin,
        out string? error)
    {
        error = null;

        switch (want, got)
        {
            case (null, null):
                return true;

            case (DataAxis w, DataAxis g):
                if (w.Offset != g.Offset ||
                    w.Cell != g.Cell ||
                    w.Signed != g.Signed ||
                    w.Count != g.Count ||
                    BitConverter.DoubleToInt64Bits(w.Scale.Factor) != BitConverter.DoubleToInt64Bits(g.Scale.Factor) ||
                    BitConverter.DoubleToInt64Bits(w.Scale.Offset) != BitConverter.DoubleToInt64Bits(g.Scale.Offset))
                {
                    error = $"{mapLabel} {side} EEPROM axis mismatch.";
                    return false;
                }

                if (hasVerifyBin && !TryVerifyDataAxisBinPoints(mapLabel, side, w, g, verifyBin, out error))
                    return false;

                return true;

            case (IndexAxis w, IndexAxis g) when w.Count == g.Count:
                return true;

            case (LabelAxis w, LabelAxis g):
                if (w.Labels.Count != g.Labels.Count)
                {
                    error = $"{mapLabel} {side} free-editable axis count mismatch.";
                    return false;
                }

                for (int i = 0; i < w.Labels.Count; i++)
                {
                    if (!TryGetLabelNumeric(w, i, out double v1) || !TryGetLabelNumeric(g, i, out double v2))
                    {
                        error = $"{mapLabel} {side} free-editable label could not be parsed at point {i}.";
                        return false;
                    }

                    // Free-editable KP values are stored as 32-bit IEEE float.
                    double tol = 1e-5 * Math.Max(Math.Abs(v1), 1.0);
                    if (Math.Abs(v1 - v2) > tol)
                    {
                        error = $"{mapLabel} {side} free-editable label {v1} != {v2} at point {i}.";
                        return false;
                    }
                }
                return true;

            // Non-numeric label axis falls back to an ordinal index axis of the same count.
            case (LabelAxis w, IndexAxis g)
                when w.Labels.Count == g.Count && !TryBuildFreeEditableBytes(w, g.Count, out _):
                return true;

            // Curve Y axis is always unused in format 292 and reads back as Index(1).
            case (LabelAxis w, IndexAxis g) when isCurveY && w.Labels.Count == 1 && g.Count == 1:
                return true;

            // Omitted axis on a curve/map writes unused DS_ORDINAL and reads back as Index(expectedCount).
            case (null, IndexAxis g) when g.Count == expectedCount:
                return true;

            // Scalar with an explicit Index(1) writes unused axis and reads back as null.
            case (IndexAxis w, null) when w.Count == 1:
                return true;

            default:
                error = $"{mapLabel} {side} axis kind mismatch: want {want?.GetType().Name ?? "null"}, got {got?.GetType().Name ?? "null"}.";
                return false;
        }
    }

    private static bool TryVerifyDataAxisBinPoints(
        string mapLabel,
        string side,
        DataAxis want,
        DataAxis got,
        ReadOnlySpan<byte> bin,
        out string? error)
    {
        int wStep = want.Cell.ByteSize();
        int gStep = got.Cell.ByteSize();
        for (int i = 0; i < want.Count; i++)
        {
            if (!want.Cell.TryReadRaw(bin, want.Offset + i * wStep, want.Signed, out double wRaw) ||
                !got.Cell.TryReadRaw(bin, got.Offset + i * gStep, got.Signed, out double gRaw))
            {
                error = $"{mapLabel} {side} axis BIN decode failed at point {i}.";
                return false;
            }

            double wPhys = want.Scale.ToPhysical(wRaw);
            double gPhys = got.Scale.ToPhysical(gRaw);
            if (BitConverter.DoubleToInt64Bits(wPhys) != BitConverter.DoubleToInt64Bits(gPhys))
            {
                error = $"{mapLabel} {side} axis BIN value differs at point {i}.";
                return false;
            }
        }

        error = null;
        return true;
    }

    private static bool TryGetLabelNumeric(LabelAxis axis, int index, out double value)
    {
        if (axis.NumericValues is { Count: int count } && count == axis.Labels.Count)
        {
            value = axis.NumericValues[index];
            return double.IsFinite(value);
        }

        return double.TryParse(axis.Labels[index].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               double.IsFinite(value);
    }

    private sealed class WriteStats
    {
        public int FreeEditableAxes;
        public int OrdinalFallbackAxes;
        public int ReplacedChars;
    }

    private sealed record PreparedMap(
        MapEntry Map,
        string KpName,
        string KpId,
        string KpComment,
        string WrittenName,
        string WrittenId,
        string WrittenComment,
        int WrittenRadix,
        string? WrittenFolder,
        string WrittenUnit,
        string Label);

    private sealed class ByteBuf
    {
        private byte[] _buffer;
        private int _length;

        public ByteBuf(int initialCapacity)
        {
            _buffer = new byte[Math.Max(64, initialCapacity)];
        }

        public int Length => _length;

        public ReadOnlySpan<byte> AsSpan() => _buffer.AsSpan(0, _length);

        public byte[] ToArray() => _buffer.AsSpan(0, _length).ToArray();

        public void WriteU8(byte v)
        {
            EnsureCapacity(1);
            _buffer[_length++] = v;
        }

        public void WriteI16(short v)
        {
            EnsureCapacity(2);
            BinaryPrimitives.WriteInt16LittleEndian(_buffer.AsSpan(_length, 2), v);
            _length += 2;
        }

        public void WriteU32(uint v)
        {
            EnsureCapacity(4);
            BinaryPrimitives.WriteUInt32LittleEndian(_buffer.AsSpan(_length, 4), v);
            _length += 4;
        }

        public void WriteI32(int v)
        {
            EnsureCapacity(4);
            BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_length, 4), v);
            _length += 4;
        }

        public void WriteI64(long v)
        {
            EnsureCapacity(8);
            BinaryPrimitives.WriteInt64LittleEndian(_buffer.AsSpan(_length, 8), v);
            _length += 8;
        }

        public void WriteF64(double v)
        {
            EnsureCapacity(8);
            BinaryPrimitives.WriteDoubleLittleEndian(_buffer.AsSpan(_length, 8), v);
            _length += 8;
        }

        public void WriteBytes(ReadOnlySpan<byte> src)
        {
            if (src.IsEmpty)
                return;
            EnsureCapacity(src.Length);
            src.CopyTo(_buffer.AsSpan(_length, src.Length));
            _length += src.Length;
        }

        public void WriteZeros(int count)
        {
            if (count <= 0)
                return;
            EnsureCapacity(count);
            _buffer.AsSpan(_length, count).Clear();
            _length += count;
        }

        public void PatchU32(int offset, uint v) =>
            BinaryPrimitives.WriteUInt32LittleEndian(_buffer.AsSpan(offset, 4), v);

        private void EnsureCapacity(int additional)
        {
            int needed = _length + additional;
            if (needed <= _buffer.Length)
                return;

            int newCapacity = _buffer.Length * 2;
            if (newCapacity < needed)
                newCapacity = needed;
            Array.Resize(ref _buffer, newCapacity);
        }
    }
}
