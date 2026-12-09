namespace MapPackCore.Kp;

/// <summary>
/// Layout-profile binary reader for WinOLS .kp map packs across WinOLS 1.x through 5.x.
/// Detects the matching record and folder layout via exact-length framing and structural
/// invariants, then delegates validation and <see cref="MapEntry"/> construction to <see cref="KpMapBuilder"/>.
/// </summary>
internal static class KpBinaryReader
{
    private const uint BuiltInMyMaps = 9000;
    private const uint BuiltInHexdump = 9001;
    private const uint BuiltInPotentialMaps = 9002;
    private const uint BuiltInDeletedMaps = 2554;

    private const int RadixDec = 10;
    private const int MinMapRecordBytes = 64;
    private const int MinFolderEntryBytes = 17;
    private const int MaxMultiLangEntries = 1024;
    private const int MaxFolderMultiLangEntries = 64;
    private const int MaxFolderByteArrayLen = 65_536;
    private const int MaxEnumEntries = 1_048_576;
    private const int MaxStringBytes = 12_582_912;
    private const int MaxPlausibleSide = 1_000_000;
    private const uint MaxFolders = Constants.MaxRecords + 4;

    private static readonly KpFolderLayout Folder1x = new(
        HasMultiLangName: false, HasNulStrings: true, HasExtraMetaAndString: false, TailBytes: 0);

    private static readonly KpFolderLayout Folder17 = new(
        HasMultiLangName: false, HasNulStrings: true, HasExtraMetaAndString: true, TailBytes: 0);

    private static readonly KpFolderLayout Folder224 = new(
        HasMultiLangName: false, HasNulStrings: true, HasExtraMetaAndString: true, TailBytes: 1);

    private static readonly KpFolderLayout Folder3x = new(
        HasMultiLangName: false, HasNulStrings: true, HasExtraMetaAndString: true, TailBytes: 11);

    private static readonly KpFolderLayout Folder4x = new(
        HasMultiLangName: true, HasNulStrings: false, HasExtraMetaAndString: true, TailBytes: 11);

    private static readonly KpFolderLayout Folder5x = new(
        HasMultiLangName: true, HasNulStrings: false, HasExtraMetaAndString: true, TailBytes: 15);

    private static readonly KpFolderLayout[] AllFolderLayouts =
        [Folder5x, Folder4x, Folder3x, Folder224, Folder17, Folder1x];

    private static readonly KpLayout Layout1x = new(
        ApproxEra: 110,
        UsesZipContainer: false,
        HasNulStrings: true,
        HasMultiLangStrings: false,
        HasLinkAndComment: false,
        MidHeaderPadBytes: 53,
        HasPreOffsetDouble: false,
        HasAxisSkipBytes: false,
        HasAxisIdAndLabels: false,
        AxisTailPadBytes: 0,
        HasAxisEnumBlock: false,
        TrailerPreSkipBytes: 0,
        HasMapSkipBytes: false,
        HasMapLineSkipBytes: false,
        HasMapEnumTable: false,
        MapTailBytes: 0,
        FolderLayouts: [Folder1x]);

    private static readonly KpLayout Layout17Zip = Layout1x with
    {
        ApproxEra = 240,
        UsesZipContainer = true,
        MidHeaderPadBytes = 57,
        HasAxisSkipBytes = true,
        FolderLayouts = [Folder17],
    };

    private static readonly KpLayout Layout224 = Layout17Zip with
    {
        ApproxEra = 292,
        HasLinkAndComment = true,
        HasPreOffsetDouble = true,
        FolderLayouts = [Folder224],
    };

    private static readonly KpLayout Layout3xEarly = Layout224 with
    {
        ApproxEra = 330,
        MidHeaderPadBytes = 113,
        TrailerPreSkipBytes = 4,
        HasMapSkipBytes = true,
        FolderLayouts = [Folder3x],
    };

    private static readonly KpLayout Layout3xLate = Layout3xEarly with
    {
        ApproxEra = 400,
        HasMultiLangStrings = true,
        HasAxisIdAndLabels = true,
        TrailerPreSkipBytes = 24,
        HasMapLineSkipBytes = true,
    };

    private static readonly KpLayout Layout4x = Layout3xLate with
    {
        ApproxEra = 520,
        HasNulStrings = false,
        AxisTailPadBytes = 4,
        HasMapEnumTable = true,
        MapTailBytes = 12,
        FolderLayouts = [Folder4x],
    };

    private static readonly KpLayout Layout45To5 = Layout4x with
    {
        ApproxEra = 750,
        MapTailBytes = 16,
        FolderLayouts = [Folder5x, Folder4x],
    };

    private static readonly KpLayout Layout5Latest = Layout45To5 with
    {
        ApproxEra = 900,
        HasAxisEnumBlock = true,
        MapTailBytes = 20,
        FolderLayouts = [Folder5x],
    };

    private static readonly KpLayout[] ZipLayouts =
        [Layout45To5, Layout5Latest, Layout224, Layout4x, Layout3xLate, Layout3xEarly, Layout17Zip];

    private static readonly KpLayout[] InlineLayouts = [Layout1x];

    public static ReadResult Read(ReadOnlySpan<byte> file, uint version, int? binLength, ReadOnlySpan<byte> binBytes = default)
    {
        int searchFrom = version >= KpContainer.ModernHeaderEra ? 24 : 20;
        if (file.Length < searchFrom)
            return ReadResult.Fail("This is not a WinOLS map pack (KP) file.");

        int pos = searchFrom;
        while (pos <= file.Length - 4)
        {
            int rel = file.Slice(pos).IndexOf(KpContainer.PackMark);
            if (rel < 0)
                break;

            int at = pos + rel;
            int bodyOffset = at + 4;
            pos = at + 1;

            bool isZipHeader = IsZipMapListHeader(file, bodyOffset);
            if (TryReadOrProbeMapList(
                    file, bodyOffset, version, fixedLayout: null, requireFolderMarkForInline: true,
                    materialize: true, reportError: isZipHeader,
                    out KpLayout? matchedLayout, out List<KpRawMap>? records, out int afterMapsOffset, out string? error))
            {
                return BuildPackFromRecords(file, afterMapsOffset, version, matchedLayout, records!, binLength, binBytes);
            }

            if (isZipHeader)
                return ReadResult.Fail(error!);
        }

        return ReadResult.Fail("The map list inside the KP file was not found.");
    }

    /// <summary>
    /// Reads a format-292 map list and folder table starting immediately after
    /// <see cref="KpContainer.PackMark"/>. Used by <see cref="Kp292Reader"/> after validating the outer container.
    /// </summary>
    internal static ReadResult ReadAfterPackMark(
        ReadOnlySpan<byte> file, int offsetAfterPackMark, uint version, int? binLength, ReadOnlySpan<byte> binBytes = default)
    {
        if (!TryReadOrProbeMapList(
                file, offsetAfterPackMark, version, fixedLayout: Layout224, requireFolderMarkForInline: false,
                materialize: true, reportError: true,
                out _, out List<KpRawMap>? records, out int afterMapsOffset, out string? error))
        {
            return ReadResult.Fail(error!);
        }

        return BuildPackFromRecords(file, afterMapsOffset, version, Layout224, records!, binLength, binBytes);
    }

    private static ReadResult BuildPackFromRecords(
        ReadOnlySpan<byte> file, int afterMapsOffset, uint version, KpLayout? layout,
        List<KpRawMap> records, int? binLength, ReadOnlySpan<byte> binBytes)
    {
        var notes = new List<string>();
        Dictionary<uint, string> folders = ReadFolders(file, afterMapsOffset, version, layout, records, out string? folderNote);
        if (folderNote is not null)
            notes.Add($"Folder table skipped: {folderNote}.");

        return KpMapBuilder.BuildPack(version, records, folders, binLength, binBytes, notes);
    }

    private static bool IsZipMapListHeader(ReadOnlySpan<byte> file, int offset) =>
        offset + 9 <= file.Length &&
        file[offset] == KpContainer.PackFlag &&
        file.Slice(offset + 5, 4).SequenceEqual(KpContainer.ZipLocal);

    private static bool HasFolderMarkAt(ReadOnlySpan<byte> data, int offset) =>
        BinCursor.TryReadU32At(data, offset, out uint nextMark) && nextMark == KpContainer.FolderMark;

    private static bool TryUnwrapZipMapList(ref BinCursor c, out byte[] inner, out string? error)
    {
        inner = [];
        if (!c.TryReadU32(out uint zipLen) || zipLen > (uint)c.Remaining || !c.TryReadSlice((int)zipLen, out var zipSlice))
            return Fail("The map list ends too early inside the zip container.", out error);

        if (!KpContainer.TryReadZipEntry(zipSlice, out inner, out error))
            return false;

        if (inner.Length == 0 || inner[0] != 0)
        {
            inner = [];
            return Fail("The map list inside the KP file is not as expected: map list does not start with 0.", out error);
        }

        error = null;
        return true;
    }

    private static bool TryReadOrProbeMapList(
        ReadOnlySpan<byte> file, int offset, uint version, KpLayout? fixedLayout,
        bool requireFolderMarkForInline, bool materialize, bool reportError,
        out KpLayout? matchedLayout, out List<KpRawMap>? records, out int afterMapsOffset, out string? error)
    {
        matchedLayout = fixedLayout;
        records = null;
        afterMapsOffset = 0;
        error = null;

        var c = new BinCursor(file, offset);

        if (fixedLayout is not null)
        {
            byte isCompressed = 0;
            if (fixedLayout.UsesZipContainer && (!c.TryReadU8(out isCompressed) || isCompressed > 1))
                return FailIf(reportError, "The map list inside the KP file has an invalid compression flag.", out error);

            if (isCompressed != 0)
            {
                if (!TryUnwrapZipMapList(ref c, out byte[] inner, out error) ||
                    !TryReadFixedRecords(inner, 1, fixedLayout, requireExactEnd: true, requireFolderMark: false, materialize, reportError, out records, out _, out error))
                {
                    return false;
                }

                afterMapsOffset = c.Position;
                return true;
            }

            return TryReadFixedRecords(file, c.Position, fixedLayout, requireExactEnd: false, requireFolderMark: requireFolderMarkForInline, materialize, reportError, out records, out afterMapsOffset, out error);
        }

        if (IsZipMapListHeader(file, offset))
        {
            c.TrySkip(1);
            if (!TryUnwrapZipMapList(ref c, out byte[] inner, out error) ||
                !TryProbeRecords(inner, 1, ZipLayouts, version, requireExactEnd: true, requireFolderMark: false, materialize, reportError, out matchedLayout, out records, out _, out error))
            {
                return false;
            }

            afterMapsOffset = c.Position;
            return true;
        }

        // Legacy packs without a compression flag probe InlineLayouts first so packs whose
        // map count is a multiple of 256 (leading byte 0x00) match without misinterpreting the count.
        bool legacyFirst = version < KpContainer.ModernHeaderEra;
        for (int pass = 0; pass < 2; pass++)
        {
            bool tryInline = legacyFirst ? pass == 0 : pass == 1;
            if (!tryInline && (offset >= file.Length || file[offset] != 0))
                continue;

            int probeAt = tryInline ? offset : offset + 1;
            KpLayout[] candidates = tryInline ? InlineLayouts : ZipLayouts;
            if (TryProbeRecords(file, probeAt, candidates, version, requireExactEnd: false, requireFolderMark: requireFolderMarkForInline, materialize, reportError: false, out matchedLayout, out records, out afterMapsOffset, out _))
                return true;
        }

        error = reportError ? $"This KP file (format {version}) uses an unsupported map layout." : null;
        return false;
    }

    private static bool TryReadFixedRecords(
        ReadOnlySpan<byte> data, int offset, KpLayout layout, bool requireExactEnd, bool requireFolderMark,
        bool materialize, bool reportError, out List<KpRawMap>? records, out int endOffset, out string? error)
    {
        records = null;
        endOffset = 0;

        var c = new BinCursor(data, offset);
        if (!TryReadMapCount(ref c, reportError, out uint count, out error) ||
            !TryReadRecordsBody(ref c, count, layout, materialize, out records, out _, out error))
        {
            return false;
        }

        if (requireExactEnd && c.Remaining != 0)
        {
            records = null;
            error = reportError ? $"{c.Remaining} bytes are left after the last map: the layout is not supported." : null;
            return false;
        }

        if (requireFolderMark && !HasFolderMarkAt(data, c.Position))
        {
            records = null;
            return FailIf(reportError, "The inline map list does not end at the expected section marker.", out error);
        }

        endOffset = c.Position;
        error = null;
        return true;
    }

    private static bool TryProbeRecords(
        ReadOnlySpan<byte> data, int offset, KpLayout[] candidates, uint version,
        bool requireExactEnd, bool requireFolderMark, bool materialize, bool reportError,
        out KpLayout? matchedLayout, out List<KpRawMap>? records, out int endOffset, out string? error)
    {
        matchedLayout = null;
        records = null;
        endOffset = 0;
        error = null;

        var header = new BinCursor(data, offset);
        if (!TryReadMapCount(ref header, reportError, out uint count, out error))
            return false;

        int recordsStart = header.Position;
        if (count == 0)
        {
            if ((requireExactEnd && header.Remaining != 0) || (requireFolderMark && !HasFolderMarkAt(data, recordsStart)))
            {
                error = reportError ? $"This KP file (format {version}) uses an unsupported map layout." : null;
                return false;
            }

            if (materialize)
                records = [];
            endOffset = recordsStart;
            return true;
        }

        Span<int> order = stackalloc int[candidates.Length];
        BuildProbeOrder(candidates, version, order);

        // Pass 1: zero-allocation structural probe across candidate layouts.
        KpLayout? bestLayout = null;
        int bestPlausible = 0;
        int bestEndOffset = 0;

        for (int i = 0; i < order.Length; i++)
        {
            KpLayout candidate = candidates[order[i]];
            var probe = new BinCursor(data, recordsStart);
            if (!TryReadRecordsBody(ref probe, count, candidate, materialize: false, out _, out int plausibleCount, out _))
                continue;

            if ((requireExactEnd && probe.Remaining != 0) || (requireFolderMark && !HasFolderMarkAt(data, probe.Position)))
                continue;

            if (plausibleCount <= bestPlausible)
                continue;

            bestLayout = candidate;
            bestPlausible = plausibleCount;
            bestEndOffset = probe.Position;
            if (plausibleCount == (int)count)
                break;
        }

        if (bestLayout is null)
        {
            error = reportError ? $"This KP file (format {version}) uses an unsupported map layout." : null;
            return false;
        }

        // Pass 2: materialize records only for the winning layout.
        if (materialize)
        {
            var reader = new BinCursor(data, recordsStart);
            if (!TryReadRecordsBody(ref reader, count, bestLayout, materialize: true, out records, out _, out error))
                return false;
        }

        matchedLayout = bestLayout;
        endOffset = bestEndOffset;
        return true;
    }

    private static void BuildProbeOrder(KpLayout[] layouts, uint version, Span<int> indices)
    {
        for (int i = 0; i < layouts.Length; i++)
            indices[i] = i;

        // Insertion sort by distance to coarse era so typical files match on the first candidate.
        for (int i = 1; i < indices.Length; i++)
        {
            int cur = indices[i];
            long curDist = Math.Abs((long)version - layouts[cur].ApproxEra);
            int j = i - 1;
            while (j >= 0 && Math.Abs((long)version - layouts[indices[j]].ApproxEra) > curDist)
            {
                indices[j + 1] = indices[j];
                j--;
            }
            indices[j + 1] = cur;
        }
    }

    private static bool TryReadMapCount(ref BinCursor c, bool reportError, out uint count, out string? error)
    {
        error = null;
        if (!c.TryReadU32(out count))
            return FailIf(reportError, "The map list ends too early (missing map count).", out error);

        if (count > Constants.MaxRecords)
        {
            error = reportError ? $"The map list states {count} maps, exceeding the {Constants.MaxRecords} map limit." : null;
            return false;
        }

        return (long)count * MinMapRecordBytes <= c.Remaining || FailShort(c.Position, reportError, out error);
    }

    private static bool TryReadRecordsBody(
        ref BinCursor c, uint count, KpLayout layout, bool materialize,
        out List<KpRawMap>? records, out int plausibleCount, out string? error)
    {
        records = materialize && count == 0 ? [] : null;
        plausibleCount = 0;
        error = null;

        List<KpRawMap>? list = null;
        for (uint i = 0; i < count; i++)
        {
            if (!TryReadMapRecord(ref c, layout, materialize, out KpRawMap? rec, out bool plausible, out error))
                return false;

            if (plausible)
                plausibleCount++;

            if (materialize)
            {
                list ??= new List<KpRawMap>(Math.Min((int)count, 256));
                list.Add(rec!);
            }
        }

        if (list is not null)
            records = list;
        return true;
    }

    private static bool IsPlausibleRecord(
        int org, int dorg, int width, byte reciprocal, byte signed,
        int kpCols, int kpRows, int storedCols, int storedRows,
        int precision, double factor, double offset, bool ax0Plausible, bool ax1Plausible)
    {
        // Broad bounds reject misaligned probes while leaving unsupported flags for per-map skipping in KpMapBuilder.
        if (org is < 0 or > 10 || dorg is < 0 or > 16 || width is < 0 or > 16 ||
            reciprocal > 4 || signed > 4 ||
            kpCols is < 0 or > MaxPlausibleSide || kpRows is < 0 or > MaxPlausibleSide ||
            storedCols is < 0 or > MaxPlausibleSide || storedRows is < 0 or > MaxPlausibleSide ||
            precision is < -16 or > 64 || !double.IsFinite(factor) || !double.IsFinite(offset))
        {
            return false;
        }

        // Only check axes actually referenced by the map organization (scalar=2 uses none, curve=3 uses X only).
        return org switch { 2 => true, 3 => ax0Plausible, _ => ax0Plausible && ax1Plausible };
    }

    private static bool IsPlausibleAxis(
        int source, int dorg, int width, byte backwards, byte reciprocal, byte signed,
        int precision, double factor, double offset) =>
        source is >= 0 and <= 16 && backwards <= 4 && reciprocal <= 4 &&
        (source == 0 || // ordinal axes do not use cell width or data-type fields
         (dorg is >= 0 and <= 16 && width is >= 0 and <= 16 && signed <= 4 &&
          precision is >= -16 and <= 64 && double.IsFinite(factor) && double.IsFinite(offset)));

    private static bool TryReadMapRecord(
        ref BinCursor c, KpLayout layout, bool materialize, out KpRawMap? rec, out bool plausible, out string? error)
    {
        rec = null;
        plausible = false;

        string comment = string.Empty;
        if (layout.HasLinkAndComment)
        {
            if (!c.TrySkip(5)) // selection flag + linked-map ID
                return FailShort(c.Position, materialize, out error);
            if (!TryReadMultiLangString(ref c, layout, materialize, out comment, out error))
                return false;
        }

        if (!c.TrySkip(1)) // map flag
            return FailShort(c.Position, materialize, out error);
        if (!TryReadMultiLangString(ref c, layout, materialize, out string name, out error))
            return false;

        if (!c.TryReadI32(out int org) ||
            !c.TrySkip(4) || // view window mode
            !c.TryReadI32(out int dorg) ||
            !c.TryReadI32(out int width) ||
            !c.TryReadI32(out int radix) ||
            !c.TryReadU32(out uint folderId))
        {
            return FailShort(c.Position, materialize, out error);
        }

        if (radix is not (10 or 16 or 2))
            radix = RadixDec;

        if (!TryReadKpString(ref c, layout.HasNulStrings, allowUnknownCode: false, materialize, out string id, out _, out error))
            return false;

        // Metadata padding, display min/max ranges, flags, dimensions, cursor, and precision.
        if (!c.TrySkip(layout.MidHeaderPadBytes) ||
            !c.TryReadU8(out byte reciprocal) ||
            !c.TryReadU8(out byte signed) ||
            !c.TrySkip(2) || // difference and percent view toggles
            !c.TryReadI32(out int kpCols) ||
            !c.TryReadI32(out int kpRows) ||
            !c.TrySkip(8) || // cursor (2 x i32)
            !c.TryReadI32(out int precision))
        {
            return FailShort(c.Position, materialize, out error);
        }

        // Value description, unit, scaling, and BIN address metadata.
        if (!TryReadKpString(ref c, layout.HasNulStrings, allowUnknownCode: false, materialize, out string valueDesc, out _, out error) ||
            !TryReadKpString(ref c, layout.HasNulStrings, allowUnknownCode: true, materialize, out string unit, out int unitCode, out error))
        {
            return false;
        }

        if (!c.TryReadF64(out double factor) ||
            !c.TryReadF64(out double offset) ||
            !c.TryReadU32(out uint start) ||
            !c.TrySkip(4) || // end address (unused; size is computed from dimensions)
            !c.TryReadU32(out uint imageSize) ||
            (layout.HasPreOffsetDouble && !c.TrySkip(8)) || // reciprocal pre-offset double
            !c.TrySkip(12) || // pre-transfer address + segment index/start
            !c.TryReadU32(out uint imageSize2) ||
            !c.TrySkip(4)) // segment offset
        {
            return FailShort(c.Position, materialize, out error);
        }

        if (!TryReadAxis(ref c, layout, materialize, out KpRawAxis? ax0, out bool ax0Plausible, out error) ||
            !TryReadAxis(ref c, layout, materialize, out KpRawAxis? ax1, out bool ax1Plausible, out error))
        {
            return false;
        }

        // Post-axis trailer: view header (6B), stored dimensions, display block (66B), and optional stride/enum/tail fields.
        int skipBytes = 0;
        int lineSkipBytes = 0;
        if (!c.TrySkip(6) ||
            !c.TryReadI32(out int storedCols) ||
            !c.TryReadI32(out int storedRows) ||
            !c.TrySkip(66 + layout.TrailerPreSkipBytes) ||
            (layout.HasMapSkipBytes && !c.TryReadI32(out skipBytes)) ||
            (layout.HasMapLineSkipBytes && (!c.TrySkip(8) || !c.TryReadI32(out lineSkipBytes))))
        {
            return FailShort(c.Position, materialize, out error);
        }

        if (layout.HasMapEnumTable && !TrySkipEnumTable(ref c, headerBytes: 4, layout.HasNulStrings, materialize, out error))
            return false;
        if (layout.MapTailBytes > 0 && !c.TrySkip(layout.MapTailBytes))
            return FailShort(c.Position, materialize, out error);

        plausible = IsPlausibleRecord(
            org, dorg, width, reciprocal, signed, kpCols, kpRows, storedCols, storedRows,
            precision, factor, offset, ax0Plausible, ax1Plausible);

        if (materialize)
        {
            rec = new KpRawMap(
                Name: name,
                Id: id,
                Comment: comment,
                Org: org,
                Dorg: dorg,
                Width: width,
                Radix: radix,
                FolderId: folderId,
                Reciprocal: reciprocal,
                Signed: signed,
                KpCols: kpCols,
                KpRows: kpRows,
                Precision: precision,
                ValueDesc: valueDesc,
                Unit: unit,
                UnknownUnitCode: unitCode,
                Factor: factor,
                Offset: offset,
                Start: start,
                ImageSize: imageSize,
                ImageSize2: imageSize2,
                Ax0: ax0!,
                Ax1: ax1!,
                StoredCols: storedCols,
                StoredRows: storedRows,
                SkipBytes: skipBytes,
                LineSkipBytes: lineSkipBytes);
        }

        error = null;
        return true;
    }

    private static bool TryReadAxis(
        ref BinCursor c, KpLayout layout, bool materialize, out KpRawAxis? axis, out bool plausible, out string? error)
    {
        axis = null;
        plausible = false;

        if (!TryReadMultiLangString(ref c, layout, materialize, out string desc, out error) ||
            !TryReadKpString(ref c, layout.HasNulStrings, allowUnknownCode: true, materialize, out string unit, out int unitCode, out error))
            return false;

        int skipBytes = 0;
        if (!c.TryReadF64(out double factor) ||
            !c.TryReadF64(out double offset) ||
            !c.TryReadI32(out int source) ||
            !c.TryReadU32(out uint addr) ||
            !c.TryReadI32(out int dorg) ||
            !c.TryReadI32(out int width) ||
            !c.TrySkip(4) || // axis display radix
            !c.TryReadU8(out byte backwards) ||
            !c.TryReadU8(out byte reciprocal) ||
            (layout.HasPreOffsetDouble && !c.TrySkip(8)) || // reciprocal pre-offset double
            (layout.HasAxisSkipBytes && !c.TryReadI32(out skipBytes)) ||
            (layout.HasAxisEnumBlock && !c.TrySkip(4)) ||
            !c.TryReadI32(out int precision) ||
            !c.TryReadU8(out byte signed))
        {
            return FailShort(c.Position, materialize, out error);
        }

        if (!TryReadOrSkipByteArray(ref c, KpContainer.MaxInnerBytes, materialize, out byte[] values, out _, out error))
            return false;
        if (!c.TrySkip(8)) // axis data header (4B) and signature field (4B)
            return FailShort(c.Position, materialize, out error);

        if (layout.HasAxisIdAndLabels)
        {
            if (!TrySkipKpString(ref c, layout.HasNulStrings, allowUnknownCode: false, materialize, out error))
                return false;

            int labelAt = c.Position;
            if (!c.TryReadI32(out int labelCount) || labelCount < 0 || labelCount > MaxEnumEntries)
            {
                error = materialize ? $"An axis text-label array has an invalid count at byte {labelAt}." : null;
                return false;
            }

            for (int i = 0; i < labelCount; i++)
            {
                if (!TryReadMultiLangString(ref c, layout, materialize: false, out _, out error))
                    return false;
            }
        }

        if (layout.AxisTailPadBytes > 0 && !c.TrySkip(layout.AxisTailPadBytes))
            return FailShort(c.Position, materialize, out error);
        if (layout.HasAxisEnumBlock && !TrySkipEnumTable(ref c, headerBytes: 8, layout.HasNulStrings, materialize, out error))
            return false;

        plausible = IsPlausibleAxis(source, dorg, width, backwards, reciprocal, signed, precision, factor, offset);

        if (materialize)
        {
            axis = new KpRawAxis(
                Desc: desc,
                Unit: unit,
                UnknownUnitCode: unitCode,
                Factor: factor,
                Offset: offset,
                Source: source,
                Addr: addr,
                Dorg: dorg,
                Width: width,
                Backwards: backwards,
                Reciprocal: reciprocal,
                SkipBytes: skipBytes,
                Precision: precision,
                Signed: signed,
                Values: values);
        }

        error = null;
        return true;
    }

    private static Dictionary<uint, string> ReadFolders(
        ReadOnlySpan<byte> file, int offset, uint version, KpLayout? layout, List<KpRawMap> records, out string? note)
    {
        var c = new BinCursor(file, offset);

        // Potential-maps section (FolderMark + state + optional embedded map list) sits before folders.
        if (!c.TryReadU32(out uint m1) || m1 != KpContainer.FolderMark || !c.TryReadI32(out int potentialState))
            return EmptyFolders("no folder table after the map list", out note);

        if (potentialState == 2)
        {
            if (!TryReadOrProbeMapList(
                    file, c.Position, version, fixedLayout: layout, requireFolderMarkForInline: true,
                    materialize: false, reportError: false,
                    out KpLayout? potentialLayout, out _, out int afterPotential, out _))
                return EmptyFolders("potential-maps section could not be skipped", out note);

            layout ??= potentialLayout;
            c = new BinCursor(file, afterPotential);
        }

        if (!c.TryReadU32(out uint m2) || m2 != KpContainer.FolderMark || !c.TryReadU32(out uint count))
            return EmptyFolders("no folder table after the map list", out note);
        if (count > MaxFolders)
            return EmptyFolders("folder count is unreasonably large", out note);
        if ((long)count * MinFolderEntryBytes > c.Remaining)
            return EmptyFolders("the folder table ends early", out note);

        int entriesOffset = c.Position;
        KpFolderLayout[] candidates = layout?.FolderLayouts ?? AllFolderLayouts;

        HashSet<uint>? mapFolderIds = null;
        Dictionary<uint, string>? bestFolders = null;
        int bestScore = int.MinValue;
        string? lastErr = null;

        foreach (KpFolderLayout candidate in candidates)
        {
            if (!TryReadFolderEntries(file, entriesOffset, count, candidate, out Dictionary<uint, string>? parsed, out int score, out string? err))
            {
                lastErr = err;
                continue;
            }

            if (candidates.Length == 1)
            {
                note = null;
                return parsed!;
            }

            if (records.Count > 0 && parsed!.Count > 0)
            {
                if (mapFolderIds is null)
                {
                    mapFolderIds = new HashSet<uint>();
                    foreach (KpRawMap rec in records)
                        mapFolderIds.Add(rec.FolderId);
                }

                foreach (uint fid in parsed.Keys)
                {
                    if (mapFolderIds.Contains(fid))
                        score += 10;
                }
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestFolders = parsed;
            }
        }

        if (bestFolders is not null)
        {
            note = null;
            return bestFolders;
        }

        return EmptyFolders(lastErr ?? "folder table layout not recognized", out note);
    }

    private static Dictionary<uint, string> EmptyFolders(string reason, out string? note)
    {
        note = reason;
        return new Dictionary<uint, string>();
    }

    private static bool TryReadFolderEntries(
        ReadOnlySpan<byte> file, int offset, uint count, KpFolderLayout folderLayout,
        out Dictionary<uint, string>? folders, out int qualityScore, out string? error)
    {
        folders = null;
        qualityScore = 0;

        var c = new BinCursor(file, offset);
        var result = new Dictionary<uint, string>();
        int score = 0;

        for (uint i = 0; i < count; i++)
        {
            if (!c.TryReadU32(out uint id) || !c.TryReadU32(out uint builtIn))
                return Fail("the folder table ends early", out error);

            string name;
            if (folderLayout.HasMultiLangName)
            {
                if (!TryReadMultiLangString(ref c, folderLayout.HasNulStrings, MaxFolderMultiLangEntries, materialize: true, out name, out int primaryLangId, out int reserved, out _))
                    return Fail("bad folder name", out error);

                score += primaryLangId is >= 0 and <= 0xFFFF ? 2 : -4;
                score += reserved == 0 ? 2 : -4;
            }
            else if (!TryReadKpString(ref c, folderLayout.HasNulStrings, allowUnknownCode: false, materialize: true, out name, out _, out _))
            {
                return Fail("bad folder name", out error);
            }

            if (name.Contains('\0'))
                return Fail("bad folder name", out error);

            if (!c.TryReadU8(out byte unusedFlag) ||
                !TryReadOrSkipByteArray(ref c, MaxFolderByteArrayLen, materialize: false, out _, out int extraLen, out _) ||
                (folderLayout.HasExtraMetaAndString && (!c.TrySkip(10) || !TrySkipKpString(ref c, folderLayout.HasNulStrings, allowUnknownCode: false, reportError: false, out _))) ||
                (folderLayout.TailBytes > 0 && !c.TrySkip(folderLayout.TailBytes)))
            {
                return Fail("the folder table ends early", out error);
            }

            score += (unusedFlag <= 1 ? 2 : -4) + (extraLen <= 64 ? 2 : -4);
            score += builtIn is 0 or BuiltInMyMaps or BuiltInHexdump or BuiltInPotentialMaps or BuiltInDeletedMaps ? 4 : -2;
            if (!string.IsNullOrEmpty(name))
                score += 1;

            if (builtIn is not (BuiltInMyMaps or BuiltInHexdump or BuiltInPotentialMaps or BuiltInDeletedMaps) &&
                !string.IsNullOrEmpty(name))
            {
                result[id] = name;
            }
        }

        if (c.Remaining == 0)
            score += 2;

        folders = result;
        qualityScore = score;
        error = null;
        return true;
    }

    private static bool TryReadKpStringSlice(
        ref BinCursor c, bool hasNulTerminator, bool allowUnknownCode, bool reportError,
        out ReadOnlySpan<byte> raw, out int code, out string? error)
    {
        raw = default;
        code = 0;
        error = null;

        int at = c.Position;
        if (!c.TryReadI32(out int len))
            return FailShort(at, reportError, out error);
        if (len == 0)
            return true;

        if (!hasNulTerminator && len < 0)
        {
            if (len is -1 or -2 or -3 || allowUnknownCode)
            {
                code = len;
                return true;
            }

            error = reportError ? $"A string in the map list has an invalid negative code ({len}) at byte {at}." : null;
            return false;
        }

        int trailing = hasNulTerminator ? 1 : 0;
        if (len < 0 || len > MaxStringBytes || len > c.Remaining - trailing || !c.TryReadSlice(len, out raw))
        {
            error = reportError ? $"A string in the map list has an impossible length ({len}) at byte {at}." : null;
            return false;
        }

        if (hasNulTerminator && (!c.TryReadU8(out byte nul) || nul != 0))
        {
            error = reportError ? $"A string in the map list is missing its NUL terminator at byte {at}." : null;
            return false;
        }

        return true;
    }

    private static bool TryReadKpString(
        ref BinCursor c, bool hasNulTerminator, bool allowUnknownCode, bool materialize,
        out string text, out int unknownCode, out string? error)
    {
        text = string.Empty;
        unknownCode = 0;
        if (!TryReadKpStringSlice(ref c, hasNulTerminator, allowUnknownCode, materialize, out var raw, out int code, out error))
            return false;

        if (!materialize)
            return true;

        if (code < 0)
        {
            text = code switch { -1 => "-", -2 => "?", -3 => "%", _ => string.Empty };
            if (code < -3)
                unknownCode = code;
            return true;
        }

        text = KpContainer.DecodeCp1252(raw);
        return true;
    }

    private static bool TrySkipKpString(
        ref BinCursor c, bool hasNulTerminator, bool allowUnknownCode, bool reportError, out string? error) =>
        TryReadKpStringSlice(ref c, hasNulTerminator, allowUnknownCode, reportError, out _, out _, out error);

    private static bool TryReadMultiLangString(
        ref BinCursor c, KpLayout layout, bool materialize, out string primary, out string? error) =>
        layout.HasMultiLangStrings
            ? TryReadMultiLangString(ref c, layout.HasNulStrings, MaxMultiLangEntries, materialize, out primary, out _, out _, out error)
            : TryReadKpString(ref c, layout.HasNulStrings, allowUnknownCode: false, materialize, out primary, out _, out error);

    private static bool TryReadMultiLangString(
        ref BinCursor c, bool hasNulTerminator, int maxEntries, bool materialize,
        out string primary, out int primaryLangId, out int reserved, out string? error)
    {
        primary = string.Empty;
        primaryLangId = 0;
        reserved = 0;

        if (!TryReadKpString(ref c, hasNulTerminator, allowUnknownCode: false, materialize, out primary, out _, out error))
            return false;
        if (!c.TryReadI32(out primaryLangId) || !c.TryReadI32(out reserved))
            return FailShort(c.Position, materialize, out error);

        int at = c.Position;
        if (!c.TryReadI32(out int count) || count < 0 || count > maxEntries)
        {
            error = materialize ? $"A multi-language text block has an invalid count at byte {at}." : null;
            return false;
        }

        for (int i = 0; i < count; i++)
        {
            if (!TrySkipKpString(ref c, hasNulTerminator, allowUnknownCode: false, materialize, out error))
                return false;
            if (!c.TrySkip(4)) // language ID
                return FailShort(c.Position, materialize, out error);
        }

        error = null;
        return true;
    }

    private static bool TryReadOrSkipByteArray(
        ref BinCursor c, int maxBytes, bool materialize, out byte[] bytes, out int length, out string? error)
    {
        bytes = [];
        int at = c.Position;
        if (!c.TryReadI32(out length) || length < 0 || length > maxBytes || !c.TryReadSlice(length, out var slice))
        {
            length = 0;
            error = materialize ? $"A byte array in the map list has an invalid length at byte {at}." : null;
            return false;
        }

        if (materialize && length > 0)
            bytes = slice.ToArray();

        error = null;
        return true;
    }

    private static bool TrySkipEnumTable(ref BinCursor c, int headerBytes, bool hasNulTerminator, bool reportError, out string? error)
    {
        if (!c.TrySkip(headerBytes))
            return FailShort(c.Position, reportError, out error);

        int intAt = c.Position;
        if (!c.TryReadI32(out int intCount) || intCount < 0 || intCount > MaxEnumEntries)
        {
            error = reportError ? $"An integer array in the map list has an invalid count at byte {intAt}." : null;
            return false;
        }

        long intBytes = (long)intCount * 4;
        if (intBytes > c.Remaining || !c.TrySkip((int)intBytes))
            return FailShort(intAt, reportError, out error);

        int strAt = c.Position;
        if (!c.TryReadI32(out int strCount) || strCount < 0 || strCount > MaxEnumEntries)
        {
            error = reportError ? $"A string array in the map list has an invalid count at byte {strAt}." : null;
            return false;
        }

        for (int i = 0; i < strCount; i++)
        {
            if (!TrySkipKpString(ref c, hasNulTerminator, allowUnknownCode: false, reportError, out error))
                return false;
        }

        error = null;
        return true;
    }

    private static bool Fail(string message, out string? error)
    {
        error = message;
        return false;
    }

    private static bool FailIf(bool reportError, string message, out string? error)
    {
        error = reportError ? message : null;
        return false;
    }

    private static bool FailShort(int at, bool reportError, out string? error)
    {
        error = reportError ? $"The map list ends too early at byte {at}." : null;
        return false;
    }

    private sealed record KpFolderLayout(
        bool HasMultiLangName,
        bool HasNulStrings,
        bool HasExtraMetaAndString,
        int TailBytes);

    private sealed record KpLayout(
        int ApproxEra,
        bool UsesZipContainer,
        bool HasNulStrings,
        bool HasMultiLangStrings,
        bool HasLinkAndComment,
        int MidHeaderPadBytes,
        bool HasPreOffsetDouble,
        bool HasAxisSkipBytes,
        bool HasAxisIdAndLabels,
        int AxisTailPadBytes,
        bool HasAxisEnumBlock,
        int TrailerPreSkipBytes,
        bool HasMapSkipBytes,
        bool HasMapLineSkipBytes,
        bool HasMapEnumTable,
        int MapTailBytes,
        KpFolderLayout[] FolderLayouts);
}

internal sealed record KpRawAxis(
    string Desc,
    string Unit,
    int UnknownUnitCode,
    double Factor,
    double Offset,
    int Source,
    uint Addr,
    int Dorg,
    int Width,
    byte Backwards,
    byte Reciprocal,
    int SkipBytes,
    int Precision,
    byte Signed,
    byte[] Values);

internal sealed record KpRawMap(
    string Name,
    string Id,
    string Comment,
    int Org,
    int Dorg,
    int Width,
    int Radix,
    uint FolderId,
    byte Reciprocal,
    byte Signed,
    int KpCols,
    int KpRows,
    int Precision,
    string ValueDesc,
    string Unit,
    int UnknownUnitCode,
    double Factor,
    double Offset,
    uint Start,
    uint ImageSize,
    uint ImageSize2,
    KpRawAxis Ax0,
    KpRawAxis Ax1,
    int StoredCols,
    int StoredRows,
    int SkipBytes,
    int LineSkipBytes);
