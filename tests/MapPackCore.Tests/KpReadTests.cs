using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using MapPackCore;

namespace MapPackCore.Tests;

public class KpReadTests
{
    private static readonly byte[] PackMark = [0x77, 0x33, 0x88, 0x11];
    private static readonly byte[] EndTag292 = [0, 0, 0, 0, 0x99, 0x78, 0x00, 0x42, 0x02, 0x00, 0x00, 0x00];
    private static readonly byte[] EndSentinel292 = [0x33, 0x88, 0x72, 0x98];
    private const uint FolderMark = 0x9863_8811;

    static KpReadTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    // Header & container validation

    [Fact]
    public void RejectsNonKpSizeMismatchUnsupportedVersionCorruptedCrcTruncatedAndTrailingBytes()
    {
        // Empty and non-KP bytes
        Assert.False(KpCodec.Read(ReadOnlySpan<byte>.Empty).IsSuccess);
        ReadResult notKp = KpCodec.Read("Not a WinOLS file at all"u8);
        Assert.False(notKp.IsSuccess);
        Assert.Contains("not a WinOLS", notKp.Error!, StringComparison.OrdinalIgnoreCase);

        // Negative binLength rejected cleanly
        byte[] valid292 = BuildSyntheticKp292(
            [SyntheticMap.Scalar("V0", "V0_C", 0x20, dorg: 1, width: 1, signed: 0, folderId: 0, imageSize: 0x1000)]);
        Assert.False(KpCodec.Read(valid292, binLength: -1).IsSuccess);

        // Size field mismatch
        byte[] wrongSize = valid292.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(wrongSize.AsSpan(20, 4), (uint)(wrongSize.Length + 1));
        ReadResult sizeErr = KpCodec.Read(wrongSize);
        Assert.False(sizeErr.IsSuccess);
        Assert.Contains(wrongSize.Length.ToString(), sizeErr.Error!);

        // Version 0 rejected cleanly
        byte[] zeroVer = valid292.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(zeroVer.AsSpan(16, 4), 0u);
        Assert.False(KpCodec.Read(zeroVer).IsSuccess);

        // Unrecognized map layout (format 999) fails cleanly and names format number
        byte[] unknownLayoutIntern = new byte[120];
        unknownLayoutIntern[0] = 0; // inner flag
        BinaryPrimitives.WriteUInt32LittleEndian(unknownLayoutIntern.AsSpan(1, 4), 1u); // 1 map with unrecognized bytes
        byte[] unknownLayoutKp = WrapRawZipInKp(999u, BuildZipIntern(unknownLayoutIntern, useDeflate: true));
        ReadResult layoutErr = KpCodec.Read(unknownLayoutKp);
        Assert.False(layoutErr.IsSuccess);
        Assert.Contains("999", layoutErr.Error!);

        // Corrupted ZIP CRC-32
        byte[] badCrc = valid292.ToArray();
        int localHeader = badCrc.AsSpan().IndexOf("PK\x03\x04"u8);
        Assert.True(localHeader >= 0);
        badCrc[localHeader + 14] ^= 0xFF; // flip byte inside local header CRC
        ReadResult crcErr = KpCodec.Read(badCrc);
        Assert.False(crcErr.IsSuccess);
        Assert.Contains("CRC-32", crcErr.Error!, StringComparison.OrdinalIgnoreCase);

        // Truncated at every boundary without throwing
        int[] cutPoints = [1, 4, 15, 20, 24, 0x60, localHeader, localHeader + 20, valid292.Length - 1];
        foreach (int len in cutPoints)
        {
            ReadResult trunc = KpCodec.Read(valid292.AsSpan(0, len));
            Assert.False(trunc.IsSuccess);
            Assert.False(string.IsNullOrWhiteSpace(trunc.Error));
        }

        // Trailing bytes past format-292 EndOffset (with file-size field patched to match) rejected
        byte[] trailing = [.. valid292, 0x33, 0x88, 0x72, 0x98];
        BinaryPrimitives.WriteUInt32LittleEndian(trailing.AsSpan(20, 4), (uint)trailing.Length);
        ReadResult trailingErr = KpCodec.Read(trailing);
        Assert.False(trailingErr.IsSuccess);
        Assert.Contains("end of the file", trailingErr.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SupportsStoredZipEntryAndRejectsEncryptedOrOversizedZipClaims()
    {
        // Stored (method 0) ZIP entry succeeds
        byte[] stored292 = BuildSyntheticKp292(
            [SyntheticMap.Scalar("StoredMap", "S_C", 0x10, dorg: 3, width: 2, signed: 0, folderId: 0, imageSize: 0x1000)],
            useDeflate: false);
        ReadResult storedRes = KpCodec.Read(stored292, binLength: 0x1000);
        Assert.True(storedRes.IsSuccess, storedRes.Error);
        MapEntry m = Assert.Single(storedRes.Pack!.Maps);
        Assert.Equal("StoredMap", m.Name);
        Assert.Equal(CellType.U16Lo, m.Cell);

        int lh = stored292.AsSpan().IndexOf("PK\x03\x04"u8);
        int cd = stored292.AsSpan().IndexOf("PK\x01\x02"u8);
        Assert.True(lh >= 0 && cd > lh);

        // Encrypted, data-descriptor, strong-encryption, and central-directory-encryption flags rejected
        foreach (ushort flag in new ushort[] { 0x0001, 0x0008, 0x0040, 0x2000 })
        {
            byte[] flagged = stored292.ToArray();
            BinaryPrimitives.WriteUInt16LittleEndian(flagged.AsSpan(lh + 6, 2), flag);
            ReadResult flagErr = KpCodec.Read(flagged);
            Assert.False(flagErr.IsSuccess);
            Assert.Contains("locked", flagErr.Error!, StringComparison.OrdinalIgnoreCase);
        }

        // Unsupported compression method rejected
        byte[] badMethod = stored292.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(badMethod.AsSpan(lh + 8, 2), 99);
        ReadResult methodErr = KpCodec.Read(badMethod);
        Assert.False(methodErr.IsSuccess);
        Assert.Contains("99", methodErr.Error!);

        // Central-directory flag and method mismatch rejected
        byte[] cdFlagMismatch = stored292.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(cdFlagMismatch.AsSpan(cd + 8, 2), 0x0002);
        Assert.False(KpCodec.Read(cdFlagMismatch).IsSuccess);

        byte[] cdMethodMismatch = stored292.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(cdMethodMismatch.AsSpan(cd + 10, 2), 8);
        Assert.False(KpCodec.Read(cdMethodMismatch).IsSuccess);

        // Oversized (>64 MiB) unpacked size claim rejected before allocation
        byte[] oversized = stored292.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(oversized.AsSpan(lh + 22, 4), (64u * 1024 * 1024) + 1);
        ReadResult bigErr = KpCodec.Read(oversized);
        Assert.False(bigErr.IsSuccess);
        Assert.Contains("limit", bigErr.Error!, StringComparison.OrdinalIgnoreCase);
    }

    // Synthetic format-292 KP tests

    [Fact]
    public void ReadsFormat292ScalarsCurvesMapsAllCellTypesAxesFoldersAndNotes()
    {
        SyntheticFolder[] folders =
        [
            new(1, 9001, "Hexdump"),
            new(0, 9000, "My maps"),
            new(10, 0, "Fuel & Spark"),
            new(11, 0, "Boost"),
        ];

        SyntheticMap[] maps =
        [
            // 0: U8 signed scalar in user folder 10
            SyntheticMap.Scalar("TempLimit", "T_LIM", 0x100, dorg: 1, width: 1, signed: 1, folderId: 10,
                factor: 0.75, offset: -48.0, unit: "°C", precision: 1),
            // 1: U16Hi unsigned scalar in built-in My maps (folder -> null)
            SyntheticMap.Scalar("NmaxHi", "NMAX_HI", 0x110, dorg: 2, width: 2, signed: 0, folderId: 0,
                factor: 0.25, offset: 0.0, unit: "rpm", precision: 0),
            // 2: U16Lo signed scalar
            SyntheticMap.Scalar("IgnTrim", "IGN_TRM", 0x120, dorg: 3, width: 2, signed: 1, folderId: 10,
                factor: 0.1, offset: -10.0, unit: "deg", precision: 2),
            // 3: U32Hi unsigned scalar
            SyntheticMap.Scalar("TimerHi", "TMR_HI", 0x130, dorg: 4, width: 4, signed: 0, folderId: 11,
                factor: 1.0, offset: 0.0, unit: "ms", precision: 0),
            // 4: U32Lo signed scalar
            SyntheticMap.Scalar("OffsetLo", "OFF_LO", 0x140, dorg: 5, width: 4, signed: 1, folderId: 11,
                factor: 0.001, offset: 0.0, unit: "mm", precision: 3),
            // 5: F32Lo float scalar
            SyntheticMap.Scalar("FloatTarget", "FLT_TGT", 0x150, dorg: 7, width: 4, signed: 0, folderId: 11,
                factor: 1.0, offset: 0.0, unit: "bar", precision: 4),
            // 6: F32Hi float scalar
            SyntheticMap.Scalar("FloatBeTarget", "FLT_BE", 0x160, dorg: 6, width: 4, signed: 0, folderId: 11,
                factor: 2.0, offset: -1.0, unit: "bar", precision: 3),
            // 7: 1D curve with EEPROM U16Lo axis
            new(Name: "BoostCurve", Id: "BST_KL", Org: 3, Dorg: 3, Width: 2, FolderId: 11,
                KpCols: 4, KpRows: 1, Start: 0x200, ImageSize: 0x2000,
                Factor: 0.01, Unit: "mbar", Precision: 2,
                Ax0: new(Desc: "Engine speed", Unit: "rpm", Factor: 40.0, Source: 1, Addr: 0x280, Dorg: 3, Width: 2)),
            // 8: 2D row-major map (org 4) with free-editable float X axis & scaled ordinal Y axis (emits ConversionNote)
            new(Name: "FuelMapRow", Id: "KF_FUEL", Org: 4, Dorg: 1, Width: 1, FolderId: 10,
                KpCols: 3, KpRows: 2, Start: 0x300, ImageSize: 0x2000,
                Factor: 0.5, Unit: "%", Precision: 1,
                Ax0: SyntheticAxis.FreeEditable("Load", "%", [10.0f, 50.5f, 100.0f]),
                Ax1: new(Desc: "Gear", Unit: "-", Factor: 1.0, Offset: 1.0, Source: 0)),
            // 9: 2D column-major map (org 5 = 2D-inv): ax0 is Y (rows=2), ax1 is X (cols=3)
            new(Name: "IgnMapColMajor", Id: "KFZW", Org: 5, Dorg: 1, Width: 1, Signed: 1, FolderId: 10,
                KpCols: 2, KpRows: 3, Start: 0x400, ImageSize: 0x2000,
                Factor: 0.75, Unit: "deg", Precision: 2,
                Ax0: new(Desc: "LoadY", Unit: "%", Factor: 0.75, Source: 1, Addr: 0x480, Dorg: 1, Width: 1, Precision: 1),
                Ax1: new(Desc: "RpmX", Unit: "rpm", Factor: 40.0, Source: 1, Addr: 0x490, Dorg: 3, Width: 2)),
            // 10: Reversed ordinal axis -> decoded as LabelAxis ["1", "0"]
            new(Name: "RevIdx", Id: "REV_IDX", Org: 3, Dorg: 1, Width: 1,
                KpCols: 2, KpRows: 1, Start: 0x500, ImageSize: 0x2000,
                Ax0: new(Desc: "RevAxis", Source: 0, Backwards: 1)),
            // 11: Skipped (reciprocal index axis)
            new(Name: "BadRecipIdx", Id: "BAD_REC", Org: 3, Dorg: 1, Width: 1,
                KpCols: 2, KpRows: 1, Start: 0x510, ImageSize: 0x2000,
                Ax0: new(Desc: "RecAxis", Source: 0, Reciprocal: 1)),
            // 12: Skipped (map reciprocal view flag)
            new(Name: "BadView", Id: "BAD_VIEW", Org: 2, Dorg: 1, Width: 1,
                Start: 0x520, ImageSize: 0x2000, Reciprocal: 1),
        ];

        byte[] kpBytes = BuildSyntheticKp292(maps, folders: folders);
        ReadResult res = KpCodec.Read(kpBytes, binLength: 0x2000);

        Assert.True(res.IsSuccess, res.Error);
        Assert.NotNull(res.Pack);
        Assert.Equal(MapFormat.Kp, res.Pack!.SourceFormat);
        Assert.Equal("WinOLS KP (format 292)", res.Pack.FormatDetail);
        Assert.Equal(0x2000u, res.Pack.BinSize);
        Assert.Equal(13, res.Pack.TotalItemsSeen);
        Assert.Equal(11, res.Pack.Maps.Count);
        Assert.Equal(2, res.Skipped.Count);

        // Verify cell types, signs, folders, CP-1252 unit
        Assert.Equal((CellType.U8, true, "Fuel & Spark", "°C"), (res.Pack.Maps[0].Cell, res.Pack.Maps[0].Signed, res.Pack.Maps[0].Folder, res.Pack.Maps[0].Unit));
        Assert.Equal((CellType.U16Hi, false, (string?)null), (res.Pack.Maps[1].Cell, res.Pack.Maps[1].Signed, res.Pack.Maps[1].Folder));
        Assert.Equal((CellType.U16Lo, true), (res.Pack.Maps[2].Cell, res.Pack.Maps[2].Signed));
        Assert.Equal((CellType.U32Hi, false), (res.Pack.Maps[3].Cell, res.Pack.Maps[3].Signed));
        Assert.Equal((CellType.U32Lo, true), (res.Pack.Maps[4].Cell, res.Pack.Maps[4].Signed));
        Assert.Equal((CellType.F32Lo, false), (res.Pack.Maps[5].Cell, res.Pack.Maps[5].Signed));
        Assert.Equal((CellType.F32Hi, false), (res.Pack.Maps[6].Cell, res.Pack.Maps[6].Signed));

        // Curve with EEPROM axis
        MapEntry curve = res.Pack.Maps[7];
        Assert.Equal(Shape.Curve, curve.Shape);
        Assert.Equal((1, 4, false), (curve.Rows, curve.Cols, curve.ColumnMajor));
        DataAxis cx = Assert.IsType<DataAxis>(curve.X);
        Assert.Equal((0x280, CellType.U16Lo, 4, "rpm"), (cx.Offset, cx.Cell, cx.Count, cx.Unit));
        Assert.IsType<IndexAxis>(curve.Y);

        // 2D row-major map with free-editable X + scaled ordinal Y note
        MapEntry mapRow = res.Pack.Maps[8];
        Assert.Equal(Shape.Map, mapRow.Shape);
        Assert.Equal((2, 3, false), (mapRow.Rows, mapRow.Cols, mapRow.ColumnMajor));
        LabelAxis lx = Assert.IsType<LabelAxis>(mapRow.X);
        Assert.Equal(["10", "50.5", "100"], lx.Labels);
        Assert.Equal([10.0, 50.5, 100.0], lx.NumericValues);
        IndexAxis iy = Assert.IsType<IndexAxis>(mapRow.Y);
        Assert.Equal((2, "Gear"), (iy.Count, iy.Name));
        ConversionNote note = Assert.Single(mapRow.Notes);
        Assert.Contains("Gear", note.Message);

        // 2D column-major map (org 5) swaps axes properly: X=ax1 (cols=3), Y=ax0 (rows=2)
        MapEntry mapCol = res.Pack.Maps[9];
        Assert.Equal(Shape.Map, mapCol.Shape);
        Assert.Equal((2, 3, true), (mapCol.Rows, mapCol.Cols, mapCol.ColumnMajor));
        DataAxis mx = Assert.IsType<DataAxis>(mapCol.X);
        DataAxis my = Assert.IsType<DataAxis>(mapCol.Y);
        Assert.Equal((0x490, 3, "RpmX"), (mx.Offset, mx.Count, mx.Name));
        Assert.Equal((0x480, 2, "LoadY"), (my.Offset, my.Count, my.Name));

        // Reversed ordinal axis decodes to reversed numeric labels
        MapEntry revIdx = res.Pack.Maps[10];
        LabelAxis revAx = Assert.IsType<LabelAxis>(revIdx.X);
        Assert.Equal(["1", "0"], revAx.Labels);
        Assert.Equal([1.0, 0.0], revAx.NumericValues);

        // Verify skipped items & reasons
        Assert.Contains(res.Skipped, s => s.Name == "BadRecipIdx" && s.Reason.Contains("1/x"));
        Assert.Contains(res.Skipped, s => s.Name == "BadView" && s.Reason.Contains("1/x"));
    }

    [Fact]
    public void RejectsFormat292BinSizeMismatchAndRecordDisagreement()
    {
        byte[] ok = BuildSyntheticKp292(
            [SyntheticMap.Scalar("M0", "M0", 0x10, imageSize: 0x1000)]);

        ReadResult mismatch = KpCodec.Read(ok, binLength: 0x2000);
        Assert.False(mismatch.IsSuccess);
        Assert.Contains("4096", mismatch.Error!);

        byte[] disagree = BuildSyntheticKp292(
        [
            SyntheticMap.Scalar("M0", "M0", 0x10, imageSize: 0x1000),
            SyntheticMap.Scalar("M1", "M1", 0x20, imageSize: 0x2000),
        ]);
        ReadResult disagreeRes = KpCodec.Read(disagree);
        Assert.False(disagreeRes.IsSuccess);
        Assert.Contains("agree", disagreeRes.Error!, StringComparison.OrdinalIgnoreCase);
    }

    // Synthetic format-804 KP tests

    [Fact]
    public void ReadsFormat804RecordsFoldersAndSkipsUnsupportedMaps()
    {
        TestKpProfile profile = GetTestProfile("4.5-folder5x");
        SyntheticFolder[] folders =
        [
            new(100, 0, "Zündung"),
            new(200, 0, "Boost"),
        ];

        SyntheticMap[] maps =
        [
            // 0: Scalar U16Lo with rational formula and unit code -3 ("%")
            new(Name: "ScalarPct", Id: "SCL_PCT", Org: 2, Dorg: 3, Width: 2, FolderId: 100,
                Precision: 2, Formula: "RATIONALFUNCTION_[0;2;-4;0;0;1]",
                UnitCode: -3, Factor: 0.5, Offset: 2.0, Start: 0x100, ImageSize: 0x4000),
            // 1: 1D curve with DataAxis and unit code -1 ("-")
            new(Name: "BoostCurve804", Id: "BST_804", Org: 3, Dorg: 2, Width: 2, Signed: 1, FolderId: 200,
                KpCols: 3, KpRows: 1, Precision: 1, UnitCode: -1, Factor: 0.01, Offset: -5.0,
                Start: 0x200, ImageSize: 0x4000,
                Ax0: new(Desc: "nmot", Unit: "rpm", Factor: 40.0, Source: 1, Addr: 0x280, Dorg: 3, Width: 2)),
            // 2: 2D column-major map (org 5) + unknown unit code -9
            new(Name: "IgnMap804", Id: "KFZW_804", Org: 5, Dorg: 1, Width: 1, Signed: 1, FolderId: 100,
                KpCols: 2, KpRows: 3, Precision: 2, UnitCode: -9, Factor: 0.75, Start: 0x300, ImageSize: 0x4000,
                Ax0: new(Desc: "rl", UnitCode: -3, Factor: 0.75, Source: 1, Addr: 0x380, Dorg: 1, Width: 1, Precision: 1),
                Ax1: new(Desc: "idx", Factor: 10.0, Source: 0)),
            // 3: Skipped (map reciprocal view flag)
            new(Name: "BadReciprocalFlag", Id: "BAD_REC", Org: 2, Dorg: 1, Width: 1, FolderId: 100,
                Unit: "-", Start: 0x400, ImageSize: 0x4000, Reciprocal: 1),
            // 4: Skipped (non-zero SkipBytes)
            new(Name: "BadSkipBytes", Id: "BAD_SKIP", Org: 2, Dorg: 1, Width: 1, FolderId: 100,
                Unit: "-", Start: 0x410, ImageSize: 0x4000, SkipBytes: 2),
            // 5: Skipped (non-linear formula)
            new(Name: "BadFormula", Id: "BAD_FRM", Org: 2, Dorg: 1, Width: 1, FolderId: 100,
                Formula: "RATIONALFUNCTION_[1;1;0;0;0;1]", Unit: "-", Start: 0x420, ImageSize: 0x4000),
        ];

        byte[] kpBytes = BuildSyntheticKpForProfile(profile, 804u, maps, folders);
        ReadResult res = KpCodec.Read(kpBytes, binLength: 0x4000);

        Assert.True(res.IsSuccess, res.Error);
        Assert.NotNull(res.Pack);
        Assert.Equal("WinOLS KP (format 804)", res.Pack!.FormatDetail);
        Assert.Equal(0x4000u, res.Pack.BinSize);
        Assert.Equal(6, res.Pack.TotalItemsSeen);
        Assert.Equal(3, res.Pack.Maps.Count);
        Assert.Equal(3, res.Skipped.Count);
        Assert.Empty(res.Notes);

        // Map 0: Scalar with rational formula & folder "Zündung"
        MapEntry m0 = res.Pack.Maps[0];
        Assert.Equal((Shape.Scalar, CellType.U16Lo, false, "%", "Zündung"), (m0.Shape, m0.Cell, m0.Signed, m0.Unit, m0.Folder));
        Assert.Equal(new LinearScale(0.5, 2.0), m0.Scale);

        // Map 1: 1D curve with DataAxis
        MapEntry m1 = res.Pack.Maps[1];
        Assert.Equal((Shape.Curve, 1, 3, false, "Boost", "-"), (m1.Shape, m1.Rows, m1.Cols, m1.ColumnMajor, m1.Folder, m1.Unit));
        DataAxis m1x = Assert.IsType<DataAxis>(m1.X);
        Assert.Equal((0x280, CellType.U16Lo, 3, "rpm"), (m1x.Offset, m1x.Cell, m1x.Count, m1x.Unit));

        // Map 2: 2D column-major map, unknown unit code note + scaled index axis note
        MapEntry m2 = res.Pack.Maps[2];
        Assert.Equal((Shape.Map, 2, 3, true, ""), (m2.Shape, m2.Rows, m2.Cols, m2.ColumnMajor, m2.Unit));
        Assert.IsType<IndexAxis>(m2.X);
        DataAxis m2y = Assert.IsType<DataAxis>(m2.Y);
        Assert.Equal((0x380, 2, "%"), (m2y.Offset, m2y.Count, m2y.Unit));
        Assert.Equal(2, m2.Notes.Count);
        Assert.Contains(m2.Notes, n => n.Message.Contains("unit number -9"));
        Assert.Contains(m2.Notes, n => n.Message.Contains("axis \"idx\""));

        // Skipped unsupported cases
        Assert.Contains(res.Skipped, s => s.Name == "BadReciprocalFlag" && s.Reason.Contains("1/x"));
        Assert.Contains(res.Skipped, s => s.Name == "BadSkipBytes" && s.Reason.Contains("SkipBytes"));
        Assert.Contains(res.Skipped, s => s.Name == "BadFormula" && s.Reason.Contains("straight line"));

        // BIN length mismatch rejected
        ReadResult wrongBin = KpCodec.Read(kpBytes, binLength: 0x2000);
        Assert.False(wrongBin.IsSuccess);
        Assert.Contains("16384", wrongBin.Error!);

        // Unreadable folder table falls back cleanly with note
        byte[] noFoldersKp = BuildSyntheticKpForProfile(
            profile, 804u, [maps[0]], folders: null, includeFolders: false,
            trailingBytes: [0xDE, 0xAD, 0xBE, 0xEF]);
        ReadResult noFoldersRes = KpCodec.Read(noFoldersKp, binLength: 0x4000);
        Assert.True(noFoldersRes.IsSuccess, noFoldersRes.Error);
        Assert.Single(noFoldersRes.Pack!.Maps);
        Assert.Null(noFoldersRes.Pack.Maps[0].Folder);
        Assert.Contains(noFoldersRes.Notes, n => n.Contains("Folder table", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void RejectsFormat804RationalFormulaWithSmallFactorDisagreementOrUnderflow()
    {
        double q31 = Math.Pow(2, -31);
        double q32 = 1.0 / (1UL << 32);

        SyntheticMap[] maps =
        [
            // Valid Q32 small factor matches formula within pure relative tolerance
            new(Name: "ValidQ32", Id: "OK_Q32", Org: 2, Dorg: 5, Width: 4, Precision: 6,
                Formula: "RATIONALFUNCTION_[0;4294967296;0;0;0;1]", UnitCode: -1, Factor: q32, Start: 0x100),
            // 2x factor mismatch at 1e-9
            new(Name: "Factor2xMismatch", Id: "BAD_2X", Org: 2, Dorg: 5, Width: 4, Precision: 6,
                Formula: "RATIONALFUNCTION_[0;500000000;0;0;0;1]", UnitCode: -1, Factor: 1e-9, Start: 0x104),
            // Opposite sign at Q31
            new(Name: "OppositeSignQ31", Id: "BAD_SIGN", Org: 2, Dorg: 5, Width: 4, Precision: 6,
                Formula: "RATIONALFUNCTION_[0;-2147483648;0;0;0;1]", UnitCode: -1, Factor: q31, Start: 0x108),
            // 1000x mismatch at 1e-12
            new(Name: "Factor1000xMismatch", Id: "BAD_1000X", Org: 2, Dorg: 5, Width: 4, Precision: 6,
                Formula: "RATIONALFUNCTION_[0;1000000000;0;0;0;1]", UnitCode: -1, Factor: 1e-12, Start: 0x10C),
            // Slope underflows to 0.0
            new(Name: "UnderflowZeroSlope", Id: "BAD_ZERO", Org: 2, Dorg: 5, Width: 4, Precision: 6,
                Formula: "RATIONALFUNCTION_[0;1e200;0;0;0;1e-200]", UnitCode: -1, Factor: 1e-10, Start: 0x110),
        ];

        byte[] kpBytes = BuildSyntheticKpForProfile(
            GetTestProfile("4.5-folder5x"), 804u, maps, [new(100, 0, "Timers")]);
        ReadResult res = KpCodec.Read(kpBytes, binLength: 0x1000);

        Assert.True(res.IsSuccess, res.Error);
        MapEntry kept = Assert.Single(res.Pack!.Maps);
        Assert.Equal("ValidQ32", kept.Name);
        Assert.Equal(4, res.Skipped.Count);
        Assert.Contains(res.Skipped, s => s.Name == "Factor2xMismatch");
        Assert.Contains(res.Skipped, s => s.Name == "OppositeSignQ31");
        Assert.Contains(res.Skipped, s => s.Name == "Factor1000xMismatch");
        Assert.Contains(res.Skipped, s => s.Name == "UnderflowZeroSlope");
    }

    [Fact]
    public void DoesNotEagerlyAllocate64MiBForTruncatedOrForgedZipSizeClaims()
    {
        const uint claimedSize = 64u * 1024 * 1024;

        static byte[] BuildForgedZip(uint unpackedSize, bool includeCentralDir)
        {
            using var z = new MemoryStream();
            z.Write("PK\x03\x04"u8);
            WriteU16(z, 20); WriteU16(z, 0); WriteU16(z, 8);
            WriteU16(z, 0); WriteU16(z, 0);
            WriteU32(z, 0); WriteU32(z, 0); WriteU32(z, unpackedSize);
            WriteU16(z, 6); WriteU16(z, 0);
            z.Write("intern"u8);

            if (includeCentralDir)
            {
                uint cdOff = (uint)z.Position;
                z.Write("PK\x01\x02"u8);
                WriteU16(z, 20); WriteU16(z, 20); WriteU16(z, 0); WriteU16(z, 8);
                WriteU16(z, 0); WriteU16(z, 0);
                WriteU32(z, 0); WriteU32(z, 0); WriteU32(z, unpackedSize);
                WriteU16(z, 6); WriteU16(z, 0); WriteU16(z, 0);
                WriteU16(z, 0); WriteU16(z, 0); WriteU32(z, 0x20u); WriteU32(z, 0u);
                z.Write("intern"u8);
                uint cdSize = (uint)z.Position - cdOff;

                z.Write("PK\x05\x06"u8);
                WriteU16(z, 0); WriteU16(z, 0); WriteU16(z, 1); WriteU16(z, 1);
                WriteU32(z, cdSize); WriteU32(z, cdOff); WriteU16(z, 0);
            }

            return z.ToArray();
        }

        byte[] kpTruncated = WrapRawZipInKp(804u, BuildForgedZip(claimedSize, includeCentralDir: false));
        byte[] kpForgedFull = WrapRawZipInKp(804u, BuildForgedZip(claimedSize, includeCentralDir: true));

        // Warm up JIT / statics before measuring thread allocations
        _ = KpCodec.Read("not kp"u8);

        long before1 = GC.GetAllocatedBytesForCurrentThread();
        ReadResult res1 = KpCodec.Read(kpTruncated);
        long alloc1 = GC.GetAllocatedBytesForCurrentThread() - before1;
        Assert.False(res1.IsSuccess);
        Assert.True(alloc1 < 1024 * 1024, $"Expected < 1 MiB allocated for truncated ZIP, got {alloc1:N0} bytes.");

        long before2 = GC.GetAllocatedBytesForCurrentThread();
        ReadResult res2 = KpCodec.Read(kpForgedFull);
        long alloc2 = GC.GetAllocatedBytesForCurrentThread() - before2;
        Assert.False(res2.IsSuccess);
        Assert.True(alloc2 < 1024 * 1024, $"Expected < 1 MiB allocated for forged ZIP, got {alloc2:N0} bytes.");
    }

    [Fact]
    public void PreservesSmallFreeEditableAxisValuesWithoutZeroingOrTruncating()
    {
        float[] f32Vals = [1e-7f, 2e-7f, 3e-7f, 1.25e-6f];
        var f32Curve = new SyntheticMap(
            Name: "SmallFloatCurve", Id: "SM_FLT", Org: 3, Dorg: 1, Width: 1,
            KpCols: 4, KpRows: 1, Start: 0x100,
            Ax0: SyntheticAxis.FreeEditable("Time", "s", f32Vals));

        byte[] u32Buf = new byte[3 * 4];
        BinaryPrimitives.WriteUInt32LittleEndian(u32Buf.AsSpan(0, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(u32Buf.AsSpan(4, 4), 2u);
        BinaryPrimitives.WriteUInt32LittleEndian(u32Buf.AsSpan(8, 4), 3u);
        var u32Curve = new SyntheticMap(
            Name: "FineU32Curve", Id: "FINE_U32", Org: 3, Dorg: 1, Width: 1,
            KpCols: 3, KpRows: 1, Start: 0x120,
            Ax0: new(Desc: "FineStep", Unit: "s", Factor: 1e-7, Source: 4, Dorg: 5, Width: 4, Precision: 7, Values: u32Buf));

        byte[] kp = BuildSyntheticKp292([f32Curve, u32Curve]);
        ReadResult read = KpCodec.Read(kp, binLength: 0x1000);
        Assert.True(read.IsSuccess, read.Error);
        Assert.Equal(2, read.Pack!.Maps.Count);

        LabelAxis axF32 = Assert.IsType<LabelAxis>(read.Pack.Maps[0].X);
        Assert.All(axF32.Labels, l => Assert.NotEqual("0", l));
        for (int i = 0; i < f32Vals.Length; i++)
        {
            double parsed = double.Parse(axF32.Labels[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(f32Vals[i], (float)parsed);
        }

        // Round-trip through XDF to verify formatted labels survive conversion intact
        WriteResult xdfOut = XdfCodec.Write(read.Pack, new XdfWriteOptions { Title = "SmallAxis", BinSize = 0x1000 });
        Assert.True(xdfOut.IsSuccess, xdfOut.Error);
        ReadResult xdfBack = XdfCodec.Read(xdfOut.Bytes!, binLength: 0x1000);
        Assert.True(xdfBack.IsSuccess, xdfBack.Error);
        LabelAxis xdfF32 = Assert.IsType<LabelAxis>(xdfBack.Pack!.Maps[0].X);
        Assert.NotNull(xdfF32.NumericValues);
        for (int i = 0; i < f32Vals.Length; i++)
            Assert.Equal(f32Vals[i], (float)xdfF32.NumericValues![i]);

        LabelAxis axU32 = Assert.IsType<LabelAxis>(read.Pack.Maps[1].X);
        Assert.Equal(["0.0000001", "0.0000002", "0.0000003"], axU32.Labels);
    }

    [Fact]
    public void ReadsFormat292UserFolderWithHighBitFolderId()
    {
        const uint highBitId = 0x8000_0001u;
        SyntheticFolder[] folders =
        [
            new(1, 9001, "Hexdump"),
            new(0, 9000, "My maps"),
            new(10, 0, "LowIdFolder"),
            new(highBitId, 0, "HighBitFolder"),
        ];

        byte[] kp = BuildSyntheticKp292(
        [
            SyntheticMap.Scalar("MapLow", "LOW", 0x100, folderId: 10, imageSize: 0x1000),
            SyntheticMap.Scalar("MapHigh", "HIGH", 0x110, folderId: highBitId, imageSize: 0x1000),
        ], folders: folders);

        ReadResult res = KpCodec.Read(kp, binLength: 0x1000);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(2, res.Pack!.Maps.Count);
        Assert.Equal("LowIdFolder", res.Pack.Maps[0].Folder);
        Assert.Equal("HighBitFolder", res.Pack.Maps[1].Folder);
    }

    [Theory]
    [InlineData("1.5-inline", 116u)]
    [InlineData("1.7-zip", 245u)]
    [InlineData("2.24", 285u)]
    [InlineData("3x-early", 330u)]
    [InlineData("3x-late", 400u)]
    [InlineData("4x", 520u)]
    [InlineData("4.5-folder4x", 600u)]
    [InlineData("4.5-folder5x", 804u)]
    [InlineData("5x-latest", 840u)]
    [InlineData("5x-future", 900u)]
    public void ReadsAllSupportedKpLayoutProfiles(string profileKey, uint version)
    {
        TestKpProfile profile = GetTestProfile(profileKey);
        byte[] kp = BuildSyntheticKpForProfile(
            profile: profile,
            version: version,
            maps: [MakeStandardCurve($"Map_{version}", $"ID_{version}", "Multi-lang comment", binSize: 0x4000)],
            folders: [new(1, 9001, "Hexdump"), new(0, 9000, "My maps"), new(10, 0, "Fueling"), new(20, 0, "Ignition")],
            withExtraLangs: profile.HasMultiLangStrings,
            withEnumLabels: profile.HasMapEnumTable);

        ReadResult res = KpCodec.Read(kp, binLength: 0x4000);
        Assert.True(res.IsSuccess, $"Profile {profileKey} (format {version}) failed: {res.Error}");
        Assert.NotNull(res.Pack);
        Assert.Equal($"WinOLS KP (format {version})", res.Pack!.FormatDetail);
        Assert.Equal(0x4000u, res.Pack.BinSize);
        Assert.Empty(res.Skipped);
        Assert.Empty(res.Notes);

        MapEntry m = Assert.Single(res.Pack.Maps);
        Assert.Equal($"Map_{version}", m.Name);
        Assert.Equal($"ID_{version}", m.Id);
        Assert.Equal(profile.HasLinkAndComment ? "Multi-lang comment" : "", m.Description);
        Assert.Equal("Fueling", m.Folder);
        Assert.Equal(Shape.Curve, m.Shape);
        Assert.Equal(0x200, m.Offset);
        Assert.Equal(3, m.Cols);
        Assert.Equal(CellType.U16Lo, m.Cell);

        LabelAxis x = Assert.IsType<LabelAxis>(m.X);
        Assert.Equal(["1000", "2500", "5000"], x.Labels);
        Assert.Equal([1000.0, 2500.0, 5000.0], x.NumericValues);
    }

    [Fact]
    public void SupportsExtraKpAxisStorageModesBackwardsAddAndSubtract()
    {
        byte[] bin = new byte[0x1000];
        // DataSource 2 (EEPROM add): raw U8 [10, 20, 30, 40] -> cumulative [10, 30, 60, 100] * 10 = [100, 300, 600, 1000]
        bin[0x300] = 10; bin[0x301] = 20; bin[0x302] = 30; bin[0x303] = 40;
        // DataSource 3 (EEPROM subtract): raw U8 [20, 30, 50] -> from 256: [156, 176, 206] * 1 = [156, 176, 206]
        bin[0x310] = 20; bin[0x311] = 30; bin[0x312] = 50;

        byte[] kp = BuildSyntheticKp292(
        [
            // 0: EEPROM backwards via backwards=1 on DataSource=1
            new(Name: "RevFlagCurve", Id: "REV_1", Org: 3, KpCols: 3, Start: 0x100,
                Ax0: new(Desc: "RevX", Unit: "rpm", Source: 1, Addr: 0x200, Backwards: 1)),
            // 1: EEPROM backwards via DataSource=5
            new(Name: "Ds5Curve", Id: "REV_5", Org: 3, KpCols: 3, Start: 0x110,
                Ax0: new(Desc: "Ds5X", Unit: "rpm", Source: 5, Addr: 0x210)),
            // 2: EEPROM add (DataSource=2)
            new(Name: "AddCurve", Id: "ADD_2", Org: 3, KpCols: 4, Start: 0x120,
                Ax0: new(Desc: "AddX", Unit: "rpm", Factor: 10.0, Source: 2, Addr: 0x300)),
            // 3: EEPROM subtract (DataSource=3)
            new(Name: "SubCurve", Id: "SUB_3", Org: 3, KpCols: 3, Start: 0x130,
                Ax0: new(Desc: "SubX", Unit: "kPa", Source: 3, Addr: 0x310)),
        ]);

        // Without BIN: reversed DataAxis maps succeed; add/subtract are skipped cleanly with a BIN-required reason
        ReadResult noBin = KpCodec.Read(kp, binLength: 0x1000);
        Assert.True(noBin.IsSuccess, noBin.Error);
        Assert.Equal(2, noBin.Pack!.Maps.Count);
        Assert.Equal(2, noBin.Skipped.Count);
        Assert.All(noBin.Skipped, s => Assert.Contains("BIN", s.Reason, StringComparison.OrdinalIgnoreCase));
        Assert.True(Assert.IsType<DataAxis>(noBin.Pack.Maps[0].X).Reverse);
        Assert.True(Assert.IsType<DataAxis>(noBin.Pack.Maps[1].X).Reverse);

        // With BIN: all 4 maps decode cleanly
        ReadResult withBin = KpCodec.Read(kp, binLength: 0x1000, binBytes: bin);
        Assert.True(withBin.IsSuccess, withBin.Error);
        Assert.Equal(4, withBin.Pack!.Maps.Count);
        Assert.Empty(withBin.Skipped);

        LabelAxis addAxis = Assert.IsType<LabelAxis>(withBin.Pack.Maps[2].X);
        Assert.Equal([100.0, 300.0, 600.0, 1000.0], addAxis.NumericValues);

        LabelAxis subAxis = Assert.IsType<LabelAxis>(withBin.Pack.Maps[3].X);
        Assert.Equal([156.0, 176.0, 206.0], subAxis.NumericValues);
    }

    [Fact]
    public void ReadsTransferredMapsHexRadixAndCompactWidthFreeEditableAxes()
    {
        byte[] u16Vals = new byte[3 * 2];
        BinaryPrimitives.WriteUInt16LittleEndian(u16Vals.AsSpan(0, 2), 100);
        BinaryPrimitives.WriteUInt16LittleEndian(u16Vals.AsSpan(2, 2), 250);
        BinaryPrimitives.WriteUInt16LittleEndian(u16Vals.AsSpan(4, 2), 500);

        byte[] kp = BuildSyntheticKp292(
        [
            // 0: Transferred map with stale End (0x150 != 0x100 + 4)
            new(Name: "ShiftedMap", Id: "SHIFTED", Org: 4, KpCols: 2, KpRows: 2, Start: 0x100, End: 0x150),
            // 1: Hex display radix (radix=16) scalar
            new(Name: "HexCodeword", Id: "CW_HEX", Org: 2, Start: 0x120, Radix: 16),
            // 2: Curve with compact U16Lo free-editable axis (width=2, backwards=1)
            new(Name: "CompactFreeCurve", Id: "FREE_U16", Org: 3, KpCols: 3, Start: 0x140,
                Ax0: new(Desc: "Load", Unit: "%", Factor: 0.5, Source: 4, Dorg: 3, Width: 2, Backwards: 1, Precision: 1, Values: u16Vals)),
        ]);

        ReadResult res = KpCodec.Read(kp, binLength: 0x1000);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Empty(res.Skipped);
        Assert.Equal(3, res.Pack!.Maps.Count);

        Assert.Equal(0x100, res.Pack.Maps[0].Offset);
        Assert.Equal("HexCodeword", res.Pack.Maps[1].Name);
        Assert.Equal(16, res.Pack.Maps[1].DisplayRadix);

        WriteResult xdfOut = XdfCodec.Write(res.Pack, new XdfWriteOptions { Title = "HexTest", BinSize = 0x1000 });
        Assert.True(xdfOut.IsSuccess, xdfOut.Error);
        string xdfXml = Encoding.UTF8.GetString(xdfOut.Bytes!);
        Assert.Contains("<outputtype>3</outputtype>", xdfXml);

        LabelAxis freeAx = Assert.IsType<LabelAxis>(res.Pack.Maps[2].X);
        Assert.Equal(["250", "125", "50"], freeAx.Labels);
        Assert.Equal([250.0, 125.0, 50.0], freeAx.NumericValues);
    }

    [Fact]
    public void ForgedRecordCountWithRepeatedPackMarksDoesNotAmplifyMemory()
    {
        var ms = new MemoryStream();
        WriteStrNul(ms, "WinOLS File");
        WriteU32(ms, 804u);
        int sizePos = (int)ms.Position;
        WriteU32(ms, 0u);
        for (int i = 0; i < 10_000; i++)
        {
            ms.Write(PackMark);
            ms.WriteByte(0); // inline
            WriteU32(ms, 65_536u); // max record count
        }

        byte[] kp = ms.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(kp.AsSpan(sizePos, 4), (uint)kp.Length);

        long before = GC.GetAllocatedBytesForCurrentThread();
        ReadResult res = KpCodec.Read(kp);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.False(res.IsSuccess);
        Assert.True(allocated < 2 * 1024 * 1024, $"Expected < 2 MiB allocated, got {allocated:N0} bytes.");
    }

    [Fact]
    public void SkipsPotentialMapsSectionBeforeFolders()
    {
        TestKpProfile profile = GetTestProfile("4.5-folder5x");
        SyntheticMap mainMap = MakeStandardCurve("MainMap", "MAIN_ID", "Main", binSize: 0x4000);
        byte[] kp = BuildSyntheticKpForProfile(
            profile: profile,
            version: 804u,
            maps: [mainMap],
            folders: [new(1, 9001, "Hexdump"), new(0, 9000, "My maps"), new(10, 0, "Torque")],
            withExtraLangs: true,
            withEnumLabels: true,
            potentialMaps: [mainMap]);

        ReadResult res = KpCodec.Read(kp, binLength: 0x4000);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Empty(res.Notes);
        MapEntry map = Assert.Single(res.Pack!.Maps);
        Assert.Equal("MainMap", map.Name);
        Assert.Equal("Torque", map.Folder);
    }

    [Fact]
    public void RejectsHighBitImageSizeAndSpansExceedingIntMax()
    {
        byte[] highBitKp = BuildSyntheticKp292(
            [new(Name: "BadSize", Id: "BAD", Org: 2, Start: 0x100, ImageSize: 0xFFFF_FFFFu)]);

        ReadResult highBitRes = KpCodec.Read(highBitKp);
        Assert.False(highBitRes.IsSuccess);
        Assert.Contains("BIN size", highBitRes.Error!, StringComparison.OrdinalIgnoreCase);

        byte[] spanPastIntMaxKp = BuildSyntheticKp292(
            [new(Name: "SpanOverflow", Id: "OVER", Org: 2, Dorg: 5, Width: 4, Start: 0x7FFF_FFFEu, End: 0x7FFF_FFFEu, ImageSize: int.MaxValue)]);

        ReadResult spanRes = KpCodec.Read(spanPastIntMaxKp);
        Assert.True(spanRes.IsSuccess, spanRes.Error);
        Assert.Empty(spanRes.Pack!.Maps);
        Assert.Single(spanRes.Skipped);
    }

    [Fact]
    public void AcceptsDifferenceAndPercentViewFlagsAndRejectsZeroFactorReversedOrdinal()
    {
        byte[] kp = BuildSyntheticKp292(
        [
            new(Name: "DiffView", Id: "DIFF", Org: 2, Start: 0x100, Difference: 1),
            new(Name: "PctView", Id: "PCT", Org: 2, Start: 0x110, Percent: 1),
            new(Name: "ZeroFactorRevOrd", Id: "ZREV", Org: 3, KpCols: 3, Start: 0x120,
                Ax0: new(Desc: "X", Unit: "", Factor: 0.0, Offset: 5.0, Source: 0, Backwards: 1)),
        ]);

        ReadResult res = KpCodec.Read(kp, binLength: 0x1000);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(2, res.Pack!.Maps.Count);
        Assert.Equal("DiffView", res.Pack.Maps[0].Name);
        Assert.Equal("PctView", res.Pack.Maps[1].Name);

        SkippedItem skipped = Assert.Single(res.Skipped);
        Assert.Equal("ZeroFactorRevOrd", skipped.Name);
        Assert.Contains("scale", skipped.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SkipsFalsePackMarkNoiseBeforeRealInlineMapList()
    {
        byte[] kp = BuildSyntheticKpForProfile(
            profile: GetTestProfile("1.5-inline"),
            version: 116u,
            maps: [MakeStandardCurve("RealMap", "REAL_ID", "", binSize: 0x1000)],
            folders: [new(10, 0, "Fuel")],
            headerNoise: [0x77, 0x33, 0x88, 0x11, 0x00, 0x00, 0x00, 0x00, 0xDE, 0xAD, 0xBE, 0xEF]);

        ReadResult res = KpCodec.Read(kp, binLength: 0x1000);
        Assert.True(res.IsSuccess, res.Error);
        MapEntry map = Assert.Single(res.Pack!.Maps);
        Assert.Equal("RealMap", map.Name);
        Assert.Equal("Fuel", map.Folder);
    }

    [Fact]
    public void UncompressedFormat292SkipsMissingFolderTableGracefully()
    {
        byte[] kp = BuildSyntheticKp292(
            [SyntheticMap.Scalar("Inline292", "INL", 0x100, imageSize: 0x1000)],
            compress: false,
            includeFolders: false);

        ReadResult res = KpCodec.Read(kp, binLength: 0x1000);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Single(res.Pack!.Maps);
        Assert.Contains(res.Notes, n => n.Contains("Folder table skipped", StringComparison.OrdinalIgnoreCase));
    }

    // Probing, folder tables, malformed inputs, format-292 & axes

    [Fact]
    public void ReadsZeroMapPacksAnd256MapLegacyInlinePack()
    {
        SyntheticFolder[] folders = [new(1, 9001, "Hexdump"), new(0, 9000, "My maps"), new(10, 0, "EmptyFolder")];

        // 0-map ZIP packs (4.5-folder5x and 5x-latest) probe folder layouts without map records
        foreach (var (profileKey, version) in new[] { ("4.5-folder5x", 804u), ("5x-latest", 840u) })
        {
            byte[] zeroZip = BuildSyntheticKpForProfile(GetTestProfile(profileKey), version, [], folders);
            ReadResult zeroRes = KpCodec.Read(zeroZip);
            Assert.True(zeroRes.IsSuccess, zeroRes.Error);
            Assert.Empty(zeroRes.Pack!.Maps);
            Assert.Empty(zeroRes.Notes);
        }

        // 0-map ZIP pack with embedded potential-maps list infers layout from potential maps
        byte[] zeroWithPotential = BuildSyntheticKpForProfile(
            GetTestProfile("4.5-folder5x"), 804u, [], folders,
            potentialMaps: [MakeStandardCurve("PotMap", "POT_1", "", binSize: 0x1000)]);
        ReadResult zeroPotRes = KpCodec.Read(zeroWithPotential);
        Assert.True(zeroPotRes.IsSuccess, zeroPotRes.Error);
        Assert.Empty(zeroPotRes.Pack!.Maps);
        Assert.Empty(zeroPotRes.Notes);

        // 0-map legacy inline pack
        byte[] zeroInline = BuildSyntheticKpForProfile(GetTestProfile("1.5-inline"), 116u, [], [new(10, 0, "Legacy")]);
        ReadResult zeroInlineRes = KpCodec.Read(zeroInline);
        Assert.True(zeroInlineRes.IsSuccess, zeroInlineRes.Error);
        Assert.Empty(zeroInlineRes.Pack!.Maps);
        Assert.Empty(zeroInlineRes.Notes);

        // 256-map legacy inline pack (count = 0x00000100 starts with 0x00 byte)
        var maps256 = new SyntheticMap[256];
        for (int i = 0; i < 256; i++)
            maps256[i] = SyntheticMap.Scalar($"M{i}", $"ID{i}", (uint)(0x100 + i), folderId: 10, imageSize: 0x1000);

        byte[] inline256 = BuildSyntheticKpForProfile(GetTestProfile("1.5-inline"), 116u, maps256, [new(10, 0, "Legacy256")]);
        ReadResult res256 = KpCodec.Read(inline256, binLength: 0x1000);
        Assert.True(res256.IsSuccess, res256.Error);
        Assert.Empty(res256.Notes);
        Assert.Equal(256, res256.Pack!.Maps.Count);
        Assert.Equal("Legacy256", res256.Pack.Maps[0].Folder);
        Assert.Equal("M255", res256.Pack.Maps[255].Name);
    }

    [Fact]
    public void ReadsUncompressedModernPackAndProbedLayout224()
    {
        // Uncompressed modern pack (compress: false on 4.5-folder5x)
        byte[] uncompressedModern = BuildSyntheticKpForProfile(
            GetTestProfile("4.5-folder5x"), 804u,
            [MakeStandardCurve("InlineModern", "MOD_1", "Inline note", binSize: 0x2000)],
            [new(10, 0, "ModernFolder")],
            compress: false);
        ReadResult modRes = KpCodec.Read(uncompressedModern, binLength: 0x2000);
        Assert.True(modRes.IsSuccess, modRes.Error);
        Assert.Empty(modRes.Notes);
        MapEntry modMap = Assert.Single(modRes.Pack!.Maps);
        Assert.Equal(("InlineModern", "ModernFolder"), (modMap.Name, modMap.Folder));

        // Layout224 probed through KpBinaryReader.Read (version 285 != 292)
        byte[] probed224 = BuildSyntheticKpForProfile(
            GetTestProfile("2.24"), 285u,
            [MakeStandardCurve("Probed224", "P224", "Comment224", binSize: 0x2000)],
            [new(10, 0, "Folder224")]);
        ReadResult p224Res = KpCodec.Read(probed224, binLength: 0x2000);
        Assert.True(p224Res.IsSuccess, p224Res.Error);
        Assert.Equal("WinOLS KP (format 285)", p224Res.Pack!.FormatDetail);
        Assert.Empty(p224Res.Notes);
        MapEntry p224Map = Assert.Single(p224Res.Pack.Maps);
        Assert.Equal(("Probed224", "Folder224", "Comment224"), (p224Map.Name, p224Map.Folder, p224Map.Description));
    }

    [Theory]
    [InlineData("4.5-folder5x", 850u, 1)]
    [InlineData("4.5-folder5x", 850u, 2)]
    [InlineData("5x-latest", 800u, 1)]
    [InlineData("5x-latest", 800u, 2)]
    [InlineData("4x", 650u, 1)]
    [InlineData("4x", 650u, 2)]
    public void DisambiguatesCrossEraAdjacentProfiles(string profileKey, uint version, int mapCount)
    {
        TestKpProfile profile = GetTestProfile(profileKey);
        var maps = new SyntheticMap[mapCount];
        for (int i = 0; i < mapCount; i++)
            maps[i] = MakeStandardCurve($"Cross_{i}", $"CID_{i}", $"Note_{i}", binSize: 0x4000, start: (uint)(0x200 + i * 0x20));

        byte[] kp = BuildSyntheticKpForProfile(
            profile, version, maps, [new(10, 0, "CrossFolder")],
            withExtraLangs: profile.HasMultiLangStrings,
            withEnumLabels: profile.HasMapEnumTable);

        ReadResult res = KpCodec.Read(kp, binLength: 0x4000);
        Assert.True(res.IsSuccess, $"Profile {profileKey} tagged {version} ({mapCount} maps) failed: {res.Error}");
        Assert.Empty(res.Notes);
        Assert.Equal(mapCount, res.Pack!.Maps.Count);
        for (int i = 0; i < mapCount; i++)
        {
            Assert.Equal($"Cross_{i}", res.Pack.Maps[i].Name);
            Assert.Equal("CrossFolder", res.Pack.Maps[i].Folder);
        }
    }

    [Fact]
    public void HandlesPotentialMapsVariantsInlineEmptyAndCorrupted()
    {
        TestKpProfile profile = GetTestProfile("4.5-folder5x");
        SyntheticMap mainMap = MakeStandardCurve("MainMap", "MAIN", "Main", binSize: 0x2000);
        SyntheticFolder[] folders = [new(10, 0, "Fuel")];

        // Inline potential-maps list (uncompressed)
        byte[] inlinePot = BuildSyntheticKpForProfile(
            profile, 804u, [mainMap], folders,
            potentialMaps: [MakeStandardCurve("PotInline", "PI", "", binSize: 0x2000)],
            potentialCompress: false);
        ReadResult inlineRes = KpCodec.Read(inlinePot, binLength: 0x2000);
        Assert.True(inlineRes.IsSuccess, inlineRes.Error);
        Assert.Empty(inlineRes.Notes);
        Assert.Equal("Fuel", Assert.Single(inlineRes.Pack!.Maps).Folder);

        // 0-map potential-maps list
        byte[] emptyPot = BuildSyntheticKpForProfile(profile, 804u, [mainMap], folders, potentialMaps: []);
        ReadResult emptyRes = KpCodec.Read(emptyPot, binLength: 0x2000);
        Assert.True(emptyRes.IsSuccess, emptyRes.Error);
        Assert.Empty(emptyRes.Notes);
        Assert.Equal("Fuel", Assert.Single(emptyRes.Pack!.Maps).Folder);

        // Corrupted potential-maps list: main maps still succeed and folder table is skipped with a note
        using var badSection = new MemoryStream();
        WriteU32(badSection, FolderMark);
        WriteI32(badSection, 2); // potentialState = 2
        badSection.Write([0x01, 0x10, 0x00, 0x00, 0x00, 0xDE, 0xAD, 0xBE, 0xEF]); // invalid ZIP payload

        byte[] corruptPot = BuildSyntheticKpForProfile(
            profile, 804u, [mainMap], folders: null, includeFolders: false,
            trailingBytes: badSection.ToArray());
        ReadResult corruptRes = KpCodec.Read(corruptPot, binLength: 0x2000);
        Assert.True(corruptRes.IsSuccess, corruptRes.Error);
        MapEntry kept = Assert.Single(corruptRes.Pack!.Maps);
        Assert.Equal("MainMap", kept.Name);
        Assert.Null(kept.Folder);
        Assert.Contains(corruptRes.Notes, n => n.Contains("Folder table skipped", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void HandlesFolderProbingTieBreakBuiltInsExtraBytesAndMalformedFolderTables()
    {
        SyntheticMap map10 = SyntheticMap.Scalar("M10", "M10", 0x100, folderId: 10, imageSize: 0x1000);

        // 1. 4.5-folder4x with trailing bytes and an empty-named folder entry (tests folder scoring/tie-break)
        byte[] tieBreakKp = BuildSyntheticKpForProfile(
            GetTestProfile("4.5-folder4x"), 804u,
            [map10],
            [new(20, 0, ""), new(10, 0, "Fuel4x")],
            trailingBytes: [0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88]);
        ReadResult tieBreakRes = KpCodec.Read(tieBreakKp, binLength: 0x1000);
        Assert.True(tieBreakRes.IsSuccess, tieBreakRes.Error);
        Assert.Empty(tieBreakRes.Notes);
        Assert.Equal("Fuel4x", Assert.Single(tieBreakRes.Pack!.Maps).Folder);

        // 2. Non-empty extraBytes in folder entry + built-in filtering for 9002 (Potential) and 2554 (Deleted)
        TestKpProfile p5x = GetTestProfile("4.5-folder5x");
        byte[] builtInAndExtraKp = BuildSyntheticKpForProfile(
            p5x, 804u,
            [
                SyntheticMap.Scalar("UserMap", "U1", 0x100, folderId: 10, imageSize: 0x1000),
                SyntheticMap.Scalar("PotFolderMap", "P1", 0x110, folderId: 20, imageSize: 0x1000),
                SyntheticMap.Scalar("DelFolderMap", "D1", 0x120, folderId: 30, imageSize: 0x1000),
            ],
            [
                new(10, 0, "UserFolder", ExtraBytes: [0x01, 0x02, 0x03, 0x04]),
                new(20, 9002, "Potential maps"),
                new(30, 2554, "Deleted maps"),
            ]);
        ReadResult builtInRes = KpCodec.Read(builtInAndExtraKp, binLength: 0x1000);
        Assert.True(builtInRes.IsSuccess, builtInRes.Error);
        Assert.Empty(builtInRes.Notes);
        Assert.Equal("UserFolder", builtInRes.Pack!.Maps[0].Folder);
        Assert.Null(builtInRes.Pack.Maps[1].Folder);
        Assert.Null(builtInRes.Pack.Maps[2].Folder);

        // 3. Malformed folder tables: each still reads maps and emits a "Folder table skipped" note
        static byte[] BuildRawFolderTail(Action<MemoryStream> writeBody)
        {
            using var ms = new MemoryStream();
            WriteU32(ms, FolderMark);
            WriteI32(ms, 0); // potentialState = 0
            writeBody(ms);
            return ms.ToArray();
        }

        static void WriteFolderEntryPrefix(MemoryStream ms, uint id, uint builtIn)
        {
            WriteU32(ms, FolderMark);
            WriteU32(ms, 1u);
            WriteU32(ms, id);
            WriteU32(ms, builtIn);
        }

        byte[][] malformedTails =
        [
            // Missing 2nd FolderMark
            BuildRawFolderTail(ms => { WriteU32(ms, 0xDEAD_BEEFu); WriteU32(ms, 1u); }),
            // count > MaxFolders
            BuildRawFolderTail(ms => { WriteU32(ms, FolderMark); WriteU32(ms, (uint)(Constants.MaxRecords + 5)); }),
            // Truncated mid-table (claims 2 folders, writes only 1 partial)
            BuildRawFolderTail(ms => { WriteU32(ms, FolderMark); WriteU32(ms, 2u); WriteU32(ms, 10u); WriteU32(ms, 0u); WriteStrLen(ms, "Cut"); }),
            // Embedded NUL in folder name
            BuildRawFolderTail(ms =>
            {
                WriteFolderEntryPrefix(ms, 10u, 0u);
                WriteI32(ms, 8); ms.Write("Bad\0Name"u8);
                WriteI32(ms, 0); WriteI32(ms, 0); WriteI32(ms, 0);
                ms.WriteByte(0); WriteI32(ms, 0); ms.Write(new byte[10]); WriteI32(ms, 0); ms.Write(new byte[15]);
            }),
            // Invalid multi-lang count (> 64)
            BuildRawFolderTail(ms =>
            {
                WriteFolderEntryPrefix(ms, 10u, 0u);
                WriteStrLen(ms, "Name");
                WriteI32(ms, 0); WriteI32(ms, 0); WriteI32(ms, 65);
                ms.Write(new byte[64]);
            }),
            // Oversized extraBytes (> 65536)
            BuildRawFolderTail(ms =>
            {
                WriteFolderEntryPrefix(ms, 10u, 0u);
                WriteStrLen(ms, "Name");
                WriteI32(ms, 0); WriteI32(ms, 0); WriteI32(ms, 0);
                ms.WriteByte(0); WriteI32(ms, 65_537); ms.Write(new byte[32]);
            }),
        ];

        foreach (byte[] badTail in malformedTails)
        {
            byte[] kp = BuildSyntheticKpForProfile(p5x, 804u, [map10], folders: null, includeFolders: false, trailingBytes: badTail);
            ReadResult res = KpCodec.Read(kp, binLength: 0x1000);
            Assert.True(res.IsSuccess, res.Error);
            MapEntry m = Assert.Single(res.Pack!.Maps);
            Assert.Equal("M10", m.Name);
            Assert.Null(m.Folder);
            Assert.Contains(res.Notes, n => n.Contains("Folder table skipped", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void ProbesMultiMapPackWithUnusedAxisGarbageAndSkipsUnsupportedMapsPerMap()
    {
        var garbageAxis = new SyntheticAxis(Source: 999, Dorg: 999, Width: 999, Signed: 99, Precision: 999, Factor: double.NaN);

        SyntheticMap[] maps =
        [
            // Kept (4): valid scalar, scalar with unused-axis garbage, curve with unused ax1 garbage, curve with ordinal-axis garbage
            SyntheticMap.Scalar("ValidMap", "OK_0", 0x100, folderId: 10, imageSize: 0x2000),
            new(Name: "ScalarGarbageAxes", Id: "OK_1", Org: 2, Start: 0x110, ImageSize: 0x2000,
                Ax0: garbageAxis, Ax1: garbageAxis),
            new(Name: "CurveGarbageAx1", Id: "OK_2", Org: 3, KpCols: 3, Start: 0x120, ImageSize: 0x2000,
                Ax0: new(Desc: "RPM", Source: 1, Addr: 0x200, Dorg: 1, Width: 1), Ax1: garbageAxis),
            new(Name: "OrdinalGarbageCell", Id: "OK_3", Org: 3, KpCols: 3, Start: 0x130, ImageSize: 0x2000,
                Ax0: new(Desc: "Idx", Source: 0, Dorg: 999, Width: 999, Signed: 99)),

            // Skipped (10): unsupported per-map fields that must not fail layout probing
            new(Name: "SkipLineStride", Id: "S1", Org: 4, KpCols: 2, KpRows: 2, Start: 0x300, ImageSize: 0x2000, LineSkipBytes: 4),
            new(Name: "SkipAxStride", Id: "S2", Org: 3, KpCols: 3, Start: 0x310, ImageSize: 0x2000,
                Ax0: new(Desc: "X", Source: 1, Addr: 0x400, SkipBytes: 2)),
            new(Name: "SkipAxRecip", Id: "S3", Org: 3, KpCols: 3, Start: 0x320, ImageSize: 0x2000,
                Ax0: new(Desc: "X", Source: 1, Addr: 0x410, Reciprocal: 1)),
            new(Name: "SkipBadSigned", Id: "S4", Org: 2, Start: 0x330, ImageSize: 0x2000, Signed: 2),
            new(Name: "SkipBadOrg", Id: "S5", Org: 9, Start: 0x340, ImageSize: 0x2000),
            new(Name: "SkipBadDorg", Id: "S6", Org: 2, Dorg: 99, Width: 1, Start: 0x350, ImageSize: 0x2000),
            new(Name: "SkipBadAxSource", Id: "S7", Org: 3, KpCols: 2, Start: 0x360, ImageSize: 0x2000,
                Ax0: new(Desc: "X", Source: 99)),
            new(Name: "SkipZeroFactor", Id: "S8", Org: 2, Start: 0x370, ImageSize: 0x2000, Factor: 0.0),
            new(Name: "SkipNanFactor", Id: "S9", Org: 2, Start: 0x380, ImageSize: 0x2000, Factor: double.NaN),
            new(Name: "SkipImageSize2", Id: "S10", Org: 2, Start: 0x390, ImageSize: 0x2000, ImageSize2: 0x4000),
        ];

        byte[] kp = BuildSyntheticKpForProfile(
            GetTestProfile("4.5-folder5x"), 804u, maps, [new(10, 0, "Main")]);
        ReadResult res = KpCodec.Read(kp, binLength: 0x2000);

        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(4, res.Pack!.Maps.Count);
        Assert.Equal(["ValidMap", "ScalarGarbageAxes", "CurveGarbageAx1", "OrdinalGarbageCell"],
            res.Pack.Maps.Select(m => m.Name).ToArray());

        Assert.Equal(10, res.Skipped.Count);
        string[] expectedSkipped =
        [
            "SkipLineStride", "SkipAxStride", "SkipAxRecip", "SkipBadSigned", "SkipBadOrg",
            "SkipBadDorg", "SkipBadAxSource", "SkipZeroFactor", "SkipNanFactor", "SkipImageSize2",
        ];
        Assert.Equal(expectedSkipped, res.Skipped.Select(s => s.Name).ToArray());
    }

    [Fact]
    public void InlineLargeStringLengthWithRepeatedPackMarksDoesNotAmplifyMemory()
    {
        var ms = new MemoryStream();
        WriteStrNul(ms, "WinOLS File");
        WriteU32(ms, 804u);
        int sizePos = (int)ms.Position;
        WriteU32(ms, 0u);

        for (int i = 0; i < 500; i++)
        {
            ms.Write(PackMark);
            ms.WriteByte(0); // uncompressed flag
            WriteU32(ms, 1u); // count = 1
            ms.WriteByte(0); // selection flag
            WriteI32(ms, -1); // linked-map ID
            WriteI32(ms, 1_000_000); // 1 MB comment length
        }

        // Trailing payload large enough for every probe's 1_000_000-byte string check to succeed
        ms.Write(new byte[1_000_100]);

        byte[] kp = ms.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(kp.AsSpan(sizePos, 4), (uint)kp.Length);

        _ = KpCodec.Read("not kp"u8);

        long before = GC.GetAllocatedBytesForCurrentThread();
        ReadResult res = KpCodec.Read(kp);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.False(res.IsSuccess);
        Assert.True(allocated < 2 * 1024 * 1024, $"Expected < 2 MiB allocated, got {allocated:N0} bytes.");
    }

    [Fact]
    public void HandlesFormat292VariableHeaderAndSentinelBounds()
    {
        // Non-empty / widened project metadata (header body != 565 bytes) parses cleanly
        byte[] wideHeader = BuildSyntheticKp292(
            [SyntheticMap.Scalar("WideMeta", "WIDE", 0x100, imageSize: 0x1000)],
            headerBodyLen: 620);
        ReadResult wideRes = KpCodec.Read(wideHeader, binLength: 0x1000);
        Assert.True(wideRes.IsSuccess, wideRes.Error);
        Assert.Equal("WideMeta", Assert.Single(wideRes.Pack!.Maps).Name);

        // Trailing bytes past EndOffset rejected
        byte[] trailing = [.. wideHeader, 0x00, 0x00, 0x00, 0x00];
        BinaryPrimitives.WriteUInt32LittleEndian(trailing.AsSpan(20, 4), (uint)trailing.Length);
        ReadResult trailingRes = KpCodec.Read(trailing);
        Assert.False(trailingRes.IsSuccess);
        Assert.Contains("end of the file", trailingRes.Error!, StringComparison.OrdinalIgnoreCase);

        // Map data overlapping EndSentinel (EndOffset falls mid-map-list) rejected
        byte[] base292 = BuildSyntheticKp292(
            [SyntheticMap.Scalar("Overlap", "OVL", 0x100, imageSize: 0x1000)]);
        int packPos = base292.AsSpan().IndexOf(PackMark);
        int endTagPos = base292.AsSpan().IndexOf(EndTag292);
        Assert.True(packPos > 0 && endTagPos > 4);

        int cutEndOffset = packPos + 12; // inside the compressed map list
        byte[] overlapping = new byte[cutEndOffset + EndSentinel292.Length];
        base292.AsSpan(0, cutEndOffset).CopyTo(overlapping);
        EndSentinel292.CopyTo(overlapping.AsSpan(cutEndOffset));
        BinaryPrimitives.WriteUInt32LittleEndian(overlapping.AsSpan(20, 4), (uint)overlapping.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(overlapping.AsSpan(endTagPos - 4, 4), (uint)cutEndOffset);

        ReadResult overlapRes = KpCodec.Read(overlapping);
        Assert.False(overlapRes.IsSuccess);
    }

    [Fact]
    public void HandlesAxisCumulativeContainerAndRadixEdgeCases()
    {
        byte[] bin = new byte[0x1000];
        // 16-bit DsEepromSub raw U16Lo: [1000, 2000, 3000] -> from 65536: [59536, 60536, 62536]
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x300, 2), 1000);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x302, 2), 2000);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x304, 2), 3000);
        // 8-bit DsEepromAdd raw U8: [0, 10, 20] -> cumulative [0, 10, 30]; reversed with factor -1 -> [-30, -10, 0] (no -0.0)
        bin[0x310] = 0; bin[0x311] = 10; bin[0x312] = 20;

        byte[] kp5x = BuildSyntheticKpForProfile(
            GetTestProfile("5x-latest"), 840u,
            [
                // 0: 16-bit DsEepromSub (forward) + non-empty HasAxisEnumBlock + unit code -2 ("?") + binary radix (2)
                new(Name: "Sub16Curve", Id: "SUB16", Org: 3, KpCols: 3, Start: 0x100, Radix: 2, UnitCode: -2,
                    Ax0: new(Desc: "Sub16X", UnitCode: -2, Source: 3, Addr: 0x300, Dorg: 3, Width: 2,
                        EnumInts: [10, 20], EnumStrings: ["Off", "On"])),
                // 1: Reversed DsEepromAdd with factor -1 to verify reversal and -0.0 normalization + invalid radix fallback
                new(Name: "RevAddCurve", Id: "RADD", Org: 3, KpCols: 3, Start: 0x110, Radix: 99,
                    Ax0: new(Desc: "RevAddX", Unit: "deg", Factor: -1.0, Source: 2, Addr: 0x310, Backwards: 1)),
                // 2: Reversed 16-bit DsEepromSub + reversed ordinal & free-editable -0.0 normalization
                new(Name: "RevSub16Curve", Id: "RSUB16", Org: 4, KpCols: 3, KpRows: 2, Start: 0x120,
                    Ax0: new(Desc: "RevSub16X", Unit: "rpm", Source: 3, Addr: 0x300, Dorg: 3, Width: 2, Backwards: 1),
                    Ax1: new(Desc: "RevOrdY", Unit: "-", Factor: -1.0, Offset: 0.0, Source: 0, Backwards: 1)),
                // 3: Free-editable axis with -0.0f normalized to +0.0
                new(Name: "NegZeroFree", Id: "NZFREE", Org: 3, KpCols: 2, Start: 0x128,
                    Ax0: SyntheticAxis.FreeEditable("Z", "s", [-0.0f, 1.0f])),
                // 4: Skipped (DsEepromSub on 32-bit cell)
                new(Name: "Sub32Skipped", Id: "SUB32", Org: 3, KpCols: 2, Start: 0x130,
                    Ax0: new(Desc: "X", Source: 3, Addr: 0x300, Dorg: 5, Width: 4)),
                // 5: Skipped (DsEepromSub on float cell)
                new(Name: "SubFloatSkipped", Id: "SUBFLT", Org: 3, KpCols: 2, Start: 0x140,
                    Ax0: new(Desc: "X", Source: 3, Addr: 0x300, Dorg: 7, Width: 4)),
                // 6: Skipped (DsEepromAdd on float cell)
                new(Name: "AddFloatSkipped", Id: "ADDFLT", Org: 3, KpCols: 2, Start: 0x150,
                    Ax0: new(Desc: "X", Source: 2, Addr: 0x300, Dorg: 7, Width: 4)),
            ],
            [new(10, 0, "Axes")]);

        // Patch saidSize to 0 to verify modern header accepts zeroed file-length field
        byte[] zeroSaidSize = kp5x.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(zeroSaidSize.AsSpan(20, 4), 0u);

        ReadResult res = KpCodec.Read(zeroSaidSize, binLength: 0x1000, binBytes: bin);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(4, res.Pack!.Maps.Count);
        Assert.Equal(3, res.Skipped.Count);

        MapEntry sub16 = res.Pack.Maps[0];
        Assert.Equal((2, "?"), (sub16.DisplayRadix, sub16.Unit));
        LabelAxis sub16Ax = Assert.IsType<LabelAxis>(sub16.X);
        Assert.Equal("?", sub16Ax.Unit);
        Assert.Equal([59536.0, 60536.0, 62536.0], sub16Ax.NumericValues);

        MapEntry revAdd = res.Pack.Maps[1];
        Assert.Equal(10, revAdd.DisplayRadix); // invalid radix 99 falls back to 10
        LabelAxis revAddAx = Assert.IsType<LabelAxis>(revAdd.X);
        Assert.Equal([-30.0, -10.0, 0.0], revAddAx.NumericValues);
        Assert.False(double.IsNegative(revAddAx.NumericValues![2])); // -0.0 normalized to +0.0

        LabelAxis revSub16Ax = Assert.IsType<LabelAxis>(res.Pack.Maps[2].X);
        Assert.Equal([62536.0, 60536.0, 59536.0], revSub16Ax.NumericValues);
        LabelAxis revOrdAx = Assert.IsType<LabelAxis>(res.Pack.Maps[2].Y);
        Assert.Equal([-1.0, 0.0], revOrdAx.NumericValues);
        Assert.False(double.IsNegative(revOrdAx.NumericValues![1]));

        LabelAxis nzFreeAx = Assert.IsType<LabelAxis>(res.Pack.Maps[3].X);
        Assert.Equal([0.0, 1.0], nzFreeAx.NumericValues);
        Assert.False(double.IsNegative(nzFreeAx.NumericValues![0]));

        Assert.Equal(["Sub32Skipped", "SubFloatSkipped", "AddFloatSkipped"], res.Skipped.Select(s => s.Name).ToArray());

        // Conflicting binLength vs binBytes.Length rejected cleanly
        ReadResult conflict = KpCodec.Read(kp5x, binLength: 0x2000, binBytes: bin);
        Assert.False(conflict.IsSuccess);
        Assert.Contains("does not match", conflict.Error!, StringComparison.OrdinalIgnoreCase);
    }

    // End-to-end KP -> XDF -> Read round-trip

    [Fact]
    public void EndToEndKpToXdfRoundTripPreservesMetadataAxesAndOrder()
    {
        SyntheticFolder[] folders =
        [
            new(1, 9001, "Hexdump"),
            new(0, 9000, "My maps"),
            new(10, 0, "Ignition"),
        ];

        byte[] kp292 = BuildSyntheticKp292(
        [
            SyntheticMap.Scalar("Nmax", "NMAX", 0x100, dorg: 3, width: 2, folderId: 10, factor: 0.25, unit: "rpm", precision: 1, imageSize: 0x1000),
            new(Name: "KFZW", Id: "KFZW_ID", Org: 5, Dorg: 1, Width: 1, Signed: 1, FolderId: 10,
                KpCols: 2, KpRows: 3, Start: 0x200, ImageSize: 0x1000,
                Factor: 0.75, Unit: "deg", Precision: 2,
                Ax0: new(Desc: "Load", Unit: "%", Factor: 0.75, Source: 1, Addr: 0x240, Precision: 1),
                Ax1: SyntheticAxis.FreeEditable("RPM", "rpm", [1000.0f, 3000.0f, 6000.0f])),
        ], folders: folders);

        ReadResult fromKp = KpCodec.Read(kp292, binLength: 0x1000);
        Assert.True(fromKp.IsSuccess, fromKp.Error);

        WriteResult xdfOut = XdfCodec.Write(fromKp.Pack!, new XdfWriteOptions
        {
            Title = "KP2XDF RoundTrip",
            Description = "Converted from format-292 KP",
            BinSize = fromKp.Pack!.BinSize,
        });
        Assert.True(xdfOut.IsSuccess, xdfOut.Error);
        Assert.Empty(xdfOut.Skipped);

        ReadResult fromXdf = XdfCodec.Read(xdfOut.Bytes!, binLength: 0x1000);
        Assert.True(fromXdf.IsSuccess, fromXdf.Error);
        Assert.Empty(fromXdf.Skipped);
        Assert.Equal(2, fromXdf.Pack!.Maps.Count);

        MapEntry s = fromXdf.Pack.Maps[0];
        Assert.Equal((Shape.Scalar, "Nmax", "Ignition", 0x100, CellType.U16Lo, false), (s.Shape, s.Name, s.Folder, s.Offset, s.Cell, s.Signed));
        Assert.Equal(new LinearScale(0.25, 0.0), s.Scale);

        MapEntry t = fromXdf.Pack.Maps[1];
        Assert.Equal((Shape.Map, "KFZW", "KFZW_ID", "Ignition", 0x200, 2, 3, true, CellType.U8, true),
            (t.Shape, t.Name, t.Description, t.Folder, t.Offset, t.Rows, t.Cols, t.ColumnMajor, t.Cell, t.Signed));
        LabelAxis tx = Assert.IsType<LabelAxis>(t.X);
        Assert.Equal(["1000", "3000", "6000"], tx.Labels);
        DataAxis ty = Assert.IsType<DataAxis>(t.Y);
        Assert.Equal((0x240, CellType.U8, 2), (ty.Offset, ty.Cell, ty.Count));
    }

    // Optional local real-KP checks (set MAPPACK_FIXTURES_DIR to run)

    [Fact]
    public void OptionalLocalRealKpParityCheck()
    {
        string? fixturesDir = Environment.GetEnvironmentVariable("MAPPACK_FIXTURES_DIR");
        if (string.IsNullOrWhiteSpace(fixturesDir) || !Directory.Exists(fixturesDir))
            return;

        foreach (string kpPath in Directory.EnumerateFiles(fixturesDir, "*.kp", SearchOption.AllDirectories))
        {
            ReadResult read = KpCodec.Read(File.ReadAllBytes(kpPath));
            Assert.True(read.IsSuccess, $"Failed reading {kpPath}: {read.Error}");
            Assert.NotNull(read.Pack);
            Assert.NotEmpty(read.Pack!.Maps);

            WriteResult xdfOut = XdfCodec.Write(read.Pack, new XdfWriteOptions
            {
                Title = Path.GetFileNameWithoutExtension(kpPath),
                BinSize = read.Pack.BinSize,
            });
            Assert.True(xdfOut.IsSuccess, $"Failed writing XDF for {kpPath}: {xdfOut.Error}");

            int? binLen = read.Pack.BinSize is { } bs ? (int)bs : null;
            ReadResult xdfBack = XdfCodec.Read(xdfOut.Bytes!, binLen);
            Assert.True(xdfBack.IsSuccess, $"Failed reading back XDF for {kpPath}: {xdfBack.Error}");
            Assert.Equal(read.Pack.Maps.Count - xdfOut.Skipped.Count, xdfBack.Pack!.Maps.Count);
            Assert.Empty(xdfBack.Skipped);

            string refXdfPath = Path.ChangeExtension(kpPath, ".xdf");
            if (!File.Exists(refXdfPath))
                continue;

            ReadResult refXdf = XdfCodec.Read(File.ReadAllBytes(refXdfPath), binLen);
            Assert.True(refXdf.IsSuccess, $"Failed reading sibling XDF {refXdfPath}: {refXdf.Error}");
            Assert.Equal(read.Pack.Maps.Count, refXdf.Pack!.Maps.Count);
            for (int i = 0; i < read.Pack.Maps.Count; i++)
            {
                MapEntry kpMap = read.Pack.Maps[i];
                MapEntry xdfMap = refXdf.Pack.Maps[i];
                Assert.Equal(
                    (kpMap.Offset, kpMap.Shape, kpMap.Rows, kpMap.Cols, kpMap.ColumnMajor, kpMap.Cell, kpMap.Signed),
                    (xdfMap.Offset, xdfMap.Shape, xdfMap.Rows, xdfMap.Cols, xdfMap.ColumnMajor, xdfMap.Cell, xdfMap.Signed));
            }
        }
    }

    // Synthetic KP builders for tests

    private sealed record TestKpProfile(
        bool UsesZipContainer, bool HasModernHeaderSize, bool HasNulStrings, bool HasMultiLangStrings,
        bool HasLinkAndComment, int MidHeaderPadBytes, bool HasPreOffsetDouble, bool HasAxisSkipBytes,
        bool HasAxisIdAndLabels, int AxisTailPadBytes, bool HasAxisEnumBlock, int TrailerPreSkipBytes,
        bool HasMapSkipBytes, bool HasMapLineSkipBytes, bool HasMapEnumTable, int MapTailBytes,
        bool FolderMultiLangName, bool FolderHasExtraMeta, int FolderTailBytes);

    private sealed record SyntheticAxis(
        string Desc = "-", string? Unit = "-", int? UnitCode = null,
        double Factor = 1.0, double Offset = 0.0, int Source = 0, uint Addr = 0,
        int Dorg = 1, int Width = 1, int Radix = 10, byte Backwards = 0, byte Reciprocal = 0,
        int SkipBytes = 0, int Precision = 0, byte Signed = 0, byte[]? Values = null,
        string[]? LabelTexts = null, int[]? EnumInts = null, string[]? EnumStrings = null)
    {
        public static readonly SyntheticAxis Default = new();

        public static SyntheticAxis FreeEditable(string desc, string unit, float[] values, int precision = 3, byte backwards = 0)
        {
            byte[] buf = new byte[values.Length * 4];
            for (int i = 0; i < values.Length; i++)
                BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(i * 4, 4), values[i]);

            return new(Desc: desc, Unit: unit, Source: 4, Dorg: 7, Width: 4, Precision: precision, Backwards: backwards, Values: buf);
        }
    }

    private sealed record SyntheticMap(
        string Name = "Map", string Id = "MAP_ID", string Comment = "",
        int Org = 2, int Dorg = 1, int Width = 1, int Radix = 10, uint FolderId = 0,
        byte Reciprocal = 0, byte Signed = 0, byte Difference = 0, byte Percent = 0,
        int KpCols = 1, int KpRows = 1, int? StoredCols = null, int? StoredRows = null,
        int Precision = 0, string Formula = "", string? Unit = "", int? UnitCode = null,
        double Factor = 1.0, double Offset = 0.0, uint Start = 0x100, uint? End = null,
        uint ImageSize = 0x1000, uint? ImageSize2 = null, int SkipBytes = 0, int LineSkipBytes = 0,
        SyntheticAxis? Ax0 = null, SyntheticAxis? Ax1 = null, int[]? EnumInts = null, string[]? EnumStrings = null)
    {
        public static SyntheticMap Scalar(
            string name, string id, uint start, int dorg = 1, int width = 1, byte signed = 0,
            uint folderId = 0, double factor = 1.0, double offset = 0.0, string unit = "",
            int precision = 0, uint imageSize = 0x2000) =>
            new(Name: name, Id: id, Org: 2, Dorg: dorg, Width: width, Signed: signed,
                FolderId: folderId, Factor: factor, Offset: offset, Unit: unit,
                Precision: precision, Start: start, ImageSize: imageSize);
    }

    private sealed record SyntheticFolder(uint Id, uint BuiltIn, string Name, byte UnusedFlag = 0, byte[]? ExtraBytes = null);

    private static TestKpProfile GetTestProfile(string key) => key switch
    {
        "1.5-inline" => new(false, false, true, false, false, 53, false, false, false, 0, false, 0, false, false, false, 0, false, false, 0),
        "1.7-zip" => new(true, false, true, false, false, 57, false, true, false, 0, false, 0, false, false, false, 0, false, true, 0),
        "2.24" => new(true, true, true, false, true, 57, true, true, false, 0, false, 0, false, false, false, 0, false, true, 1),
        "3x-early" => new(true, true, true, false, true, 113, true, true, false, 0, false, 4, true, false, false, 0, false, true, 11),
        "3x-late" => new(true, true, true, true, true, 113, true, true, true, 0, false, 24, true, true, false, 0, false, true, 11),
        "4x" => new(true, true, false, true, true, 113, true, true, true, 4, false, 24, true, true, true, 12, true, true, 11),
        "4.5-folder4x" => new(true, true, false, true, true, 113, true, true, true, 4, false, 24, true, true, true, 16, true, true, 11),
        "4.5-folder5x" => new(true, true, false, true, true, 113, true, true, true, 4, false, 24, true, true, true, 16, true, true, 15),
        "5x-latest" or "5x-future" => new(true, true, false, true, true, 113, true, true, true, 4, true, 24, true, true, true, 20, true, true, 15),
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, null),
    };

    private static SyntheticMap MakeStandardCurve(string name, string id, string comment, uint binSize, uint start = 0x200) =>
        new(
            Name: name, Id: id, Comment: comment, Org: 3, Dorg: 3, Width: 2, FolderId: 10,
            KpCols: 3, KpRows: 1, Precision: 1, Unit: "mg", Factor: 0.01,
            Start: start, ImageSize: binSize,
            Ax0: SyntheticAxis.FreeEditable("RPM", "rpm", [1000f, 2500f, 5000f], precision: 0));

    private static byte[] BuildSyntheticKpForProfile(
        TestKpProfile profile,
        uint version,
        IReadOnlyList<SyntheticMap> maps,
        IReadOnlyList<SyntheticFolder>? folders = null,
        bool? compress = null,
        bool useDeflate = true,
        bool withExtraLangs = false,
        bool withEnumLabels = false,
        byte[]? headerNoise = null,
        bool includeFolders = true,
        IReadOnlyList<SyntheticMap>? potentialMaps = null,
        bool? potentialCompress = null,
        byte[]? trailingBytes = null)
    {
        bool useZip = compress ?? profile.UsesZipContainer;

        var file = new MemoryStream();
        WriteStrNul(file, "WinOLS File");
        WriteU32(file, version);
        int sizePos = -1;
        if (profile.HasModernHeaderSize)
        {
            sizePos = (int)file.Position;
            WriteU32(file, 0u);
        }

        file.Write(new byte[16]); // minimal header padding
        if (headerNoise is not null)
            file.Write(headerNoise);

        file.Write(PackMark);
        WriteMapListSection(file, profile, maps, useZip, useDeflate, withExtraLangs, withEnumLabels);

        if (includeFolders)
        {
            WriteU32(file, FolderMark);
            if (potentialMaps is not null)
            {
                WriteI32(file, 2); // potentialState = 2 (embedded potential-maps list)
                bool potZip = potentialCompress ?? profile.UsesZipContainer;
                WriteMapListSection(file, profile, potentialMaps, potZip, useDeflate, withExtraLangs, withEnumLabels);
            }
            else
            {
                WriteI32(file, 0); // potentialState = 0
            }

            WriteFolderTable(file, profile, folders ?? [], withExtraLangs);
        }

        if (trailingBytes is not null)
            file.Write(trailingBytes);

        byte[] bytes = file.ToArray();
        if (sizePos >= 0)
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(sizePos, 4), (uint)bytes.Length);
        return bytes;
    }

    private static byte[] BuildSyntheticKp292(
        IReadOnlyList<SyntheticMap> maps,
        IReadOnlyList<SyntheticFolder>? folders = null,
        bool useDeflate = true,
        bool compress = true,
        bool includeFolders = true,
        int headerBodyLen = 565)
    {
        TestKpProfile profile = GetTestProfile("2.24");
        folders ??= [new(1, 9001, "Hexdump"), new(0, 9000, "My maps")];

        var file = new MemoryStream();
        WriteStrNul(file, "WinOLS File");
        WriteU32(file, 292u);
        int sizePos = (int)file.Position;
        WriteU32(file, 0u);
        while (file.Position < 0x60)
            file.WriteByte(0);

        WriteStrNul(file, "test.kp");
        WriteStrNul(file, "OLS 5.0 (Windows)");
        file.Write(new byte[headerBodyLen]);
        int endOffPos = (int)file.Position;
        WriteU32(file, 0u);
        file.Write(EndTag292);

        WriteStrNul(file, "Original");
        file.Write(new byte[20]);
        WriteStrNul(file, "Version 1");
        file.Write(new byte[20]);

        file.Write(PackMark);
        WriteMapListSection(file, profile, maps, compress, useDeflate, withExtraLangs: false, withEnumLabels: false);

        if (includeFolders)
        {
            WriteU32(file, FolderMark);
            WriteU32(file, 0u);
            WriteFolderTable(file, profile, folders, withExtraLangs: false);
        }

        file.Write(new byte[64]); // minimal trailer
        uint endOffset = (uint)file.Position;
        file.Write(EndSentinel292);

        byte[] bytes = file.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(sizePos, 4), (uint)bytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(endOffPos, 4), endOffset);
        return bytes;
    }

    private static void WriteMapListSection(
        Stream dst,
        TestKpProfile profile,
        IReadOnlyList<SyntheticMap> maps,
        bool compress,
        bool useDeflate,
        bool withExtraLangs,
        bool withEnumLabels)
    {
        using var mapList = new MemoryStream();
        if (compress)
            mapList.WriteByte(0); // inner flag inside ZIP "intern"
        WriteU32(mapList, (uint)maps.Count);
        foreach (SyntheticMap map in maps)
            WriteMapRecord(mapList, profile, map, withExtraLangs, withEnumLabels);

        byte[] raw = mapList.ToArray();
        if (compress)
        {
            byte[] zip = BuildZipIntern(raw, useDeflate);
            dst.WriteByte(1);
            WriteU32(dst, (uint)zip.Length);
            dst.Write(zip);
        }
        else
        {
            if (profile.UsesZipContainer)
                dst.WriteByte(0); // uncompressed flag
            dst.Write(raw);
        }
    }

    private static void WriteMapRecord(
        Stream s,
        TestKpProfile profile,
        SyntheticMap map,
        bool withExtraLangs,
        bool withEnumLabels)
    {
        if (profile.HasLinkAndComment)
        {
            s.WriteByte(0); // selection flag
            WriteI32(s, -1); // linked-map ID
            WriteMultiLang(s, profile, map.Comment, withExtraLangs);
        }

        s.WriteByte(0); // map flag
        WriteMultiLang(s, profile, map.Name, withExtraLangs);
        WriteI32(s, map.Org);
        WriteI32(s, 2); // view window mode
        WriteI32(s, map.Dorg);
        WriteI32(s, map.Width);
        WriteI32(s, map.Radix);
        WriteU32(s, map.FolderId);
        WriteKpString(s, profile.HasNulStrings, map.Id);
        s.Write(new byte[profile.MidHeaderPadBytes]);
        s.WriteByte(map.Reciprocal);
        s.WriteByte(map.Signed);
        s.WriteByte(map.Difference);
        s.WriteByte(map.Percent);
        WriteI32(s, map.KpCols);
        WriteI32(s, map.KpRows);
        WriteI32(s, 0); // cursor X
        WriteI32(s, 0); // cursor Y
        WriteI32(s, map.Precision);
        WriteKpString(s, profile.HasNulStrings, map.Formula);
        WriteKpString(s, profile.HasNulStrings, map.Unit, map.UnitCode);
        WriteF64(s, map.Factor);
        WriteF64(s, map.Offset);

        uint computedEnd = unchecked(map.Start + (uint)(Math.Max(map.KpCols, 0) * Math.Max(map.KpRows, 0) * Math.Max(map.Width, 0)));
        WriteU32(s, map.Start);
        WriteU32(s, map.End ?? computedEnd);
        WriteU32(s, map.ImageSize);
        if (profile.HasPreOffsetDouble)
            WriteF64(s, 0.0);
        WriteU32(s, 0u); // pre-transfer address
        WriteU32(s, map.Start);
        WriteU32(s, 0u);
        WriteU32(s, map.ImageSize2 ?? map.ImageSize);
        WriteU32(s, 0u);

        WriteAxis(s, profile, map.Ax0 ?? SyntheticAxis.Default, withExtraLangs, withEnumLabels);
        WriteAxis(s, profile, map.Ax1 ?? SyntheticAxis.Default, withExtraLangs, withEnumLabels);

        s.Write(new byte[6]); // view header
        WriteI32(s, map.StoredCols ?? (map.Org == 5 ? map.KpRows : map.KpCols));
        WriteI32(s, map.StoredRows ?? (map.Org == 5 ? map.KpCols : map.KpRows));
        s.Write(new byte[66 + profile.TrailerPreSkipBytes]);
        if (profile.HasMapSkipBytes)
            WriteI32(s, map.SkipBytes);
        if (profile.HasMapLineSkipBytes)
        {
            s.Write(new byte[8]);
            WriteI32(s, map.LineSkipBytes);
        }

        if (profile.HasMapEnumTable)
        {
            WriteI32(s, 0);
            int[] ints = map.EnumInts ?? (withEnumLabels ? [42] : []);
            string[] strs = map.EnumStrings ?? (withEnumLabels ? ["On"] : []);
            WriteI32(s, ints.Length);
            foreach (int v in ints)
                WriteI32(s, v);
            WriteI32(s, strs.Length);
            foreach (string str in strs)
                WriteKpString(s, profile.HasNulStrings, str);
        }

        if (profile.MapTailBytes > 0)
            s.Write(new byte[profile.MapTailBytes]);
    }

    private static void WriteAxis(
        Stream s,
        TestKpProfile profile,
        SyntheticAxis ax,
        bool withExtraLangs,
        bool withEnumLabels)
    {
        WriteMultiLang(s, profile, ax.Desc, withExtraLangs);
        WriteKpString(s, profile.HasNulStrings, ax.Unit, ax.UnitCode);
        WriteF64(s, ax.Factor);
        WriteF64(s, ax.Offset);
        WriteI32(s, ax.Source);
        WriteU32(s, ax.Addr);
        WriteI32(s, ax.Dorg);
        WriteI32(s, ax.Width);
        WriteI32(s, ax.Radix);
        s.WriteByte(ax.Backwards);
        s.WriteByte(ax.Reciprocal);
        if (profile.HasPreOffsetDouble)
            WriteF64(s, 0.0);
        if (profile.HasAxisSkipBytes)
            WriteI32(s, ax.SkipBytes);
        if (profile.HasAxisEnumBlock)
            WriteI32(s, 0);
        WriteI32(s, ax.Precision);
        s.WriteByte(ax.Signed);

        byte[] vals = ax.Values ?? [];
        WriteI32(s, vals.Length);
        if (vals.Length > 0)
            s.Write(vals);

        WriteI32(s, 0); // axis header field
        WriteI32(s, -1); // axis signature field

        if (profile.HasAxisIdAndLabels)
        {
            WriteKpString(s, profile.HasNulStrings, "AX_ID");
            string[] labels = ax.LabelTexts ?? (withEnumLabels ? ["Idle"] : []);
            WriteI32(s, labels.Length);
            foreach (string label in labels)
                WriteMultiLang(s, profile, label, withExtraLangs);
        }

        if (profile.AxisTailPadBytes > 0)
            s.Write(new byte[profile.AxisTailPadBytes]);

        if (profile.HasAxisEnumBlock)
        {
            WriteI32(s, 0);
            WriteI32(s, 0);
            int[] ints = ax.EnumInts ?? [];
            WriteI32(s, ints.Length);
            foreach (int v in ints)
                WriteI32(s, v);
            string[] strs = ax.EnumStrings ?? [];
            WriteI32(s, strs.Length);
            foreach (string str in strs)
                WriteKpString(s, profile.HasNulStrings, str);
        }
    }

    private static void WriteFolderTable(
        Stream dst,
        TestKpProfile profile,
        IReadOnlyList<SyntheticFolder> folders,
        bool withExtraLangs)
    {
        WriteU32(dst, FolderMark);
        WriteU32(dst, (uint)folders.Count);
        foreach (SyntheticFolder f in folders)
        {
            WriteU32(dst, f.Id);
            WriteU32(dst, f.BuiltIn);
            if (profile.FolderMultiLangName)
                WriteMultiLang(dst, profile, f.Name, withExtraLangs);
            else
                WriteKpString(dst, profile.HasNulStrings, f.Name);

            dst.WriteByte(f.UnusedFlag);
            byte[] extra = f.ExtraBytes ?? [];
            WriteI32(dst, extra.Length);
            if (extra.Length > 0)
                dst.Write(extra);

            if (profile.FolderHasExtraMeta)
            {
                dst.Write(new byte[10]);
                WriteKpString(dst, profile.HasNulStrings, "");
            }

            if (profile.FolderTailBytes > 0)
                dst.Write(new byte[profile.FolderTailBytes]);
        }
    }

    private static void WriteKpString(Stream s, bool hasNul, string? text, int? code = null)
    {
        if (code.HasValue && !hasNul)
            WriteI32(s, code.Value);
        else if (hasNul)
            WriteStrNul(s, text ?? "");
        else
            WriteStrLen(s, text ?? "");
    }

    private static void WriteMultiLang(Stream s, TestKpProfile profile, string text, bool withExtraLangs)
    {
        WriteKpString(s, profile.HasNulStrings, text);
        if (!profile.HasMultiLangStrings)
            return;

        WriteI32(s, 0); // primary language ID
        WriteI32(s, 0); // reserved
        if (withExtraLangs)
        {
            WriteI32(s, 1);
            WriteKpString(s, profile.HasNulStrings, text + "_DE");
            WriteI32(s, 7);
        }
        else
        {
            WriteI32(s, 0);
        }
    }

    private static byte[] WrapRawZipInKp(uint version, byte[] zipBytes)
    {
        var file = new MemoryStream();
        WriteStrNul(file, "WinOLS File");
        WriteU32(file, version);
        int sizePos = (int)file.Position;
        WriteU32(file, 0u);
        file.Write(PackMark);
        file.WriteByte(1);
        WriteU32(file, (uint)zipBytes.Length);
        file.Write(zipBytes);
        byte[] bytes = file.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(sizePos, 4), (uint)bytes.Length);
        return bytes;
    }

    private static byte[] BuildZipIntern(byte[] intern, bool useDeflate)
    {
        byte[] payload;
        ushort method;
        if (useDeflate)
        {
            using var ms = new MemoryStream();
            using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                ds.Write(intern);
            payload = ms.ToArray();
            method = 8;
        }
        else
        {
            payload = intern;
            method = 0;
        }

        uint crc = Crc32(intern);
        ReadOnlySpan<byte> name = "intern"u8;

        var z = new MemoryStream();
        // Local header
        z.Write("PK\x03\x04"u8);
        WriteU16(z, 20); WriteU16(z, 0); WriteU16(z, method); WriteU16(z, 0); WriteU16(z, 0);
        WriteU32(z, crc); WriteU32(z, (uint)payload.Length); WriteU32(z, (uint)intern.Length);
        WriteU16(z, (ushort)name.Length); WriteU16(z, 0);
        z.Write(name);
        z.Write(payload);

        // Central directory
        uint cdOffset = (uint)z.Position;
        z.Write("PK\x01\x02"u8);
        WriteU16(z, 20); WriteU16(z, 20); WriteU16(z, 0); WriteU16(z, method); WriteU16(z, 0); WriteU16(z, 0);
        WriteU32(z, crc); WriteU32(z, (uint)payload.Length); WriteU32(z, (uint)intern.Length);
        WriteU16(z, (ushort)name.Length); WriteU16(z, 0); WriteU16(z, 0); WriteU16(z, 0); WriteU16(z, 0);
        WriteU32(z, 0x20u); WriteU32(z, 0u);
        z.Write(name);
        uint cdSize = (uint)z.Position - cdOffset;

        // End of central directory
        z.Write("PK\x05\x06"u8);
        WriteU16(z, 0); WriteU16(z, 0); WriteU16(z, 1); WriteU16(z, 1);
        WriteU32(z, cdSize); WriteU32(z, cdOffset); WriteU16(z, 0);
        return z.ToArray();
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFF_FFFFu;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB8_8320u : (crc >> 1);
        }
        return ~crc;
    }

    private static void WriteU16(Stream s, ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, v); s.Write(b); }
    private static void WriteU32(Stream s, uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); s.Write(b); }
    private static void WriteI32(Stream s, int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, v); s.Write(b); }
    private static void WriteF64(Stream s, double v) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteDoubleLittleEndian(b, v); s.Write(b); }

    private static void WriteStrNul(Stream s, string text)
    {
        byte[] bytes = Encoding.GetEncoding(1252).GetBytes(text);
        WriteI32(s, bytes.Length);
        if (bytes.Length > 0)
        {
            s.Write(bytes);
            s.WriteByte(0);
        }
    }

    private static void WriteStrLen(Stream s, string text)
    {
        byte[] bytes = Encoding.GetEncoding(1252).GetBytes(text);
        WriteI32(s, bytes.Length);
        s.Write(bytes);
    }
}
