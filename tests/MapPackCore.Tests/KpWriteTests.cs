using System.Buffers.Binary;
using System.Text;
using MapPackCore;
using MapPackCore.Kp;

namespace MapPackCore.Tests;

public class KpWriteTests
{
    // Full round-trip: shapes, cell types, signs, scales, axes, folders, naming modes

    [Fact]
    public void RoundTripsScalarsCurvesMapsAllCellTypesAxesAndFolders()
    {
        var pack = new MapPack
        {
            SourceFormat = MapFormat.Xdf,
            BinSize = 0x2000,
            Maps =
            [
                // 0: U8 signed scalar with CP-1252 unit and limits
                new MapEntry
                {
                    Index = 0,
                    Name = "TempLimit",
                    Id = "T_LIM",
                    Folder = "Fuel & Spark",
                    Shape = Shape.Scalar,
                    Offset = 0x100,
                    Rows = 1,
                    Cols = 1,
                    Cell = CellType.U8,
                    Signed = true,
                    Scale = new LinearScale(0.75, -48.0),
                    Unit = "°C",
                    Decimals = 1,
                    Min = -40.0,
                    Max = 140.0,
                },
                // 1: U16Hi unsigned scalar in built-in My maps (Folder = null)
                new MapEntry
                {
                    Index = 1,
                    Name = "NmaxHi",
                    Id = "NMAX_HI",
                    Folder = null,
                    Shape = Shape.Scalar,
                    Offset = 0x110,
                    Rows = 1,
                    Cols = 1,
                    Cell = CellType.U16Hi,
                    Signed = false,
                    Scale = new LinearScale(0.25, 0.0),
                    Unit = "rpm",
                    Decimals = 0,
                },
                // 2: U16Lo signed scalar
                new MapEntry
                {
                    Index = 2,
                    Name = "IgnTrim",
                    Id = "IGN_TRM",
                    Folder = "Zündung",
                    Shape = Shape.Scalar,
                    Offset = 0x120,
                    Rows = 1,
                    Cols = 1,
                    Cell = CellType.U16Lo,
                    Signed = true,
                    Scale = new LinearScale(0.1, -10.0),
                    Unit = "deg",
                    Decimals = 2,
                },
                // 3: U32Hi unsigned scalar
                new MapEntry
                {
                    Index = 3,
                    Name = "TimerHi",
                    Id = "TMR_HI",
                    Folder = "Boost",
                    Shape = Shape.Scalar,
                    Offset = 0x130,
                    Rows = 1,
                    Cols = 1,
                    Cell = CellType.U32Hi,
                    Signed = false,
                    Scale = LinearScale.Identity,
                    Unit = "ms",
                    Decimals = 0,
                },
                // 4: U32Lo signed scalar
                new MapEntry
                {
                    Index = 4,
                    Name = "OffsetLo",
                    Id = "OFF_LO",
                    Folder = "Boost",
                    Shape = Shape.Scalar,
                    Offset = 0x140,
                    Rows = 1,
                    Cols = 1,
                    Cell = CellType.U32Lo,
                    Signed = true,
                    Scale = new LinearScale(0.001, 0.0),
                    Unit = "mm",
                    Decimals = 3,
                },
                // 5: F32Lo IEEE-754 float scalar
                new MapEntry
                {
                    Index = 5,
                    Name = "FloatTargetLo",
                    Id = "FLT_LO",
                    Folder = "Boost",
                    Shape = Shape.Scalar,
                    Offset = 0x150,
                    Rows = 1,
                    Cols = 1,
                    Cell = CellType.F32Lo,
                    Signed = false,
                    Scale = new LinearScale(1.0, 0.0),
                    Unit = "bar",
                    Decimals = 4,
                },
                // 6: F32Hi IEEE-754 float scalar
                new MapEntry
                {
                    Index = 6,
                    Name = "FloatTargetHi",
                    Id = "FLT_HI",
                    Folder = "Boost",
                    Shape = Shape.Scalar,
                    Offset = 0x160,
                    Rows = 1,
                    Cols = 1,
                    Cell = CellType.F32Hi,
                    Signed = true,
                    Scale = new LinearScale(2.0, -1.0),
                    Unit = "bar",
                    Decimals = 3,
                },
                // 7: 1D curve with EEPROM DataAxis
                new MapEntry
                {
                    Index = 7,
                    Name = "BoostCurve",
                    Id = "BST_KL",
                    Folder = "Boost",
                    Shape = Shape.Curve,
                    Offset = 0x200,
                    Rows = 1,
                    Cols = 4,
                    Cell = CellType.U16Lo,
                    Signed = false,
                    Scale = new LinearScale(0.01, 0.0),
                    Unit = "mbar",
                    Decimals = 2,
                    X = new DataAxis(0x280, CellType.U16Lo, signed: false, count: 4, new LinearScale(40.0, 0.0), unit: "rpm", decimals: 0, name: "Engine speed"),
                    Y = new IndexAxis(1),
                },
                // 8: 2D row-major map with free-editable float X axis and non-numeric ordinal fallback Y axis
                new MapEntry
                {
                    Index = 8,
                    Name = "FuelMapRow",
                    Id = "KF_FUEL",
                    Folder = "Fuel & Spark",
                    Shape = Shape.Map,
                    Offset = 0x300,
                    Rows = 2,
                    Cols = 3,
                    ColumnMajor = false,
                    Cell = CellType.U8,
                    Signed = false,
                    Scale = new LinearScale(0.5, 0.0),
                    Unit = "%",
                    Decimals = 1,
                    X = new LabelAxis(["10", "50.5", "100"], unit: "%", name: "Load"),
                    Y = new LabelAxis(["Low", "High"], unit: "-", name: "Mode"),
                },
                // 9: 2D column-major map with EEPROM axes (including F32Lo axis!)
                new MapEntry
                {
                    Index = 9,
                    Name = "IgnMapColMajor",
                    Id = "KFZW",
                    Folder = "Zündung",
                    Shape = Shape.Map,
                    Offset = 0x400,
                    Rows = 2,
                    Cols = 3,
                    ColumnMajor = true,
                    Cell = CellType.U8,
                    Signed = true,
                    Scale = new LinearScale(0.75, 0.0),
                    Unit = "deg",
                    Decimals = 2,
                    X = new DataAxis(0x490, CellType.F32Lo, signed: false, count: 3, LinearScale.Identity, unit: "rpm", decimals: 1, name: "RpmX"),
                    Y = new DataAxis(0x480, CellType.U8, signed: false, count: 2, new LinearScale(0.75, 0.0), unit: "%", decimals: 1, name: "LoadY"),
                },
            ],
        };

        KpWriteResult written = KpCodec.Write292(pack, new KpWriteOptions("FullRoundTrip", 0x2000));

        Assert.True(written.IsSuccess, written.Error);
        Assert.Equal(10, written.MapsWritten);
        Assert.Equal(1, written.FreeEditableAxes);
        Assert.Equal(1, written.OrdinalFallbackAxes);
        Assert.Equal(0, written.ReplacedNonCp1252Chars);
        Assert.Empty(written.Skipped);
        Assert.Contains(written.Notes, n => n.Contains("ordinal", StringComparison.OrdinalIgnoreCase));

        // Verify WinOLS 292 container markers
        Assert.Equal(292u, BinaryPrimitives.ReadUInt32LittleEndian(written.Bytes.AsSpan(16, 4)));
        Assert.Equal((uint)written.Bytes.Length, BinaryPrimitives.ReadUInt32LittleEndian(written.Bytes.AsSpan(20, 4)));
        Assert.Equal([0x33, 0x88, 0x72, 0x98], written.Bytes[^4..]);

        // Read back through public KpCodec.Read and check every map
        ReadResult back = KpCodec.Read(written.Bytes, binLength: 0x2000);
        Assert.True(back.IsSuccess, back.Error);
        Assert.Equal("WinOLS KP (format 292)", back.Pack!.FormatDetail);
        Assert.Equal(0x2000u, back.Pack.BinSize);
        Assert.Equal(10, back.Pack.Maps.Count);
        Assert.Empty(back.Skipped);

        // Spot-check all cell types & folders
        Assert.Equal((CellType.U8, true, "Fuel & Spark", "°C"), (back.Pack.Maps[0].Cell, back.Pack.Maps[0].Signed, back.Pack.Maps[0].Folder, back.Pack.Maps[0].Unit));
        Assert.Equal((CellType.U16Hi, false, (string?)null), (back.Pack.Maps[1].Cell, back.Pack.Maps[1].Signed, back.Pack.Maps[1].Folder));
        Assert.Equal((CellType.U16Lo, true, "Zündung"), (back.Pack.Maps[2].Cell, back.Pack.Maps[2].Signed, back.Pack.Maps[2].Folder));
        Assert.Equal((CellType.U32Hi, false), (back.Pack.Maps[3].Cell, back.Pack.Maps[3].Signed));
        Assert.Equal((CellType.U32Lo, true), (back.Pack.Maps[4].Cell, back.Pack.Maps[4].Signed));
        Assert.Equal((CellType.F32Lo, false), (back.Pack.Maps[5].Cell, back.Pack.Maps[5].Signed));
        Assert.Equal((CellType.F32Hi, true), (back.Pack.Maps[6].Cell, back.Pack.Maps[6].Signed));

        // Curve axis
        DataAxis cx = Assert.IsType<DataAxis>(back.Pack.Maps[7].X);
        Assert.Equal((0x280, CellType.U16Lo, 4, "rpm", "Engine speed"), (cx.Offset, cx.Cell, cx.Count, cx.Unit, cx.Name));

        // Row-major map: free-editable X + ordinal fallback Y
        LabelAxis lx = Assert.IsType<LabelAxis>(back.Pack.Maps[8].X);
        Assert.Equal(["10", "50.5", "100"], lx.Labels);
        IndexAxis iy = Assert.IsType<IndexAxis>(back.Pack.Maps[8].Y);
        Assert.Equal(2, iy.Count);

        // Column-major map: F32Lo X axis + U8 Y axis
        MapEntry colMap = back.Pack.Maps[9];
        Assert.Equal((Shape.Map, 2, 3, true), (colMap.Shape, colMap.Rows, colMap.Cols, colMap.ColumnMajor));
        DataAxis mx = Assert.IsType<DataAxis>(colMap.X);
        DataAxis my = Assert.IsType<DataAxis>(colMap.Y);
        Assert.Equal((0x490, CellType.F32Lo, 3, "RpmX"), (mx.Offset, mx.Cell, mx.Count, mx.Name));
        Assert.Equal((0x480, CellType.U8, 2, "LoadY"), (my.Offset, my.Cell, my.Count, my.Name));
    }

    [Fact]
    public void AppliesAllThreeKpNamingModesCorrectly()
    {
        var pack = new MapPack
        {
            SourceFormat = MapFormat.A2l,
            BinSize = 0x1000,
            Maps =
            [
                // Map with Name + Id (KP style)
                MakeScalar(0, 0x10, name: "Boost Target", id: "LDRXN", description: ""),
                // Map with Name + Description (XDF/A2L style, Id = null)
                MakeScalar(1, 0x20, name: "KFZW", id: null, description: "Ignition timing map"),
                // Map with Name only (no Id, no Description)
                MakeScalar(2, 0x30, name: "STANDALONE_C", id: null, description: ""),
            ],
        };

        // 1. AsIs
        KpWriteResult asIs = KpCodec.Write292(pack, new KpWriteOptions("AsIs", 0x1000, KpNaming.AsIs));
        Assert.True(asIs.IsSuccess, asIs.Error);
        IReadOnlyList<MapEntry> asIsMaps = KpCodec.Read(asIs.Bytes, 0x1000).Pack!.Maps;
        Assert.Equal(("Boost Target", "LDRXN"), (asIsMaps[0].Name, asIsMaps[0].Id));
        Assert.Equal(("KFZW", "Ignition timing map"), (asIsMaps[1].Name, asIsMaps[1].Id));
        Assert.Equal(("STANDALONE_C", (string?)null), (asIsMaps[2].Name, asIsMaps[2].Id));

        // 2. SwapIfIdPresent
        KpWriteResult swapped = KpCodec.Write292(pack, new KpWriteOptions("Swapped", 0x1000, KpNaming.SwapIfIdPresent));
        Assert.True(swapped.IsSuccess, swapped.Error);
        IReadOnlyList<MapEntry> swappedMaps = KpCodec.Read(swapped.Bytes, 0x1000).Pack!.Maps;
        Assert.Equal(("LDRXN", "Boost Target"), (swappedMaps[0].Name, swappedMaps[0].Id));
        Assert.Equal(("Ignition timing map", "KFZW"), (swappedMaps[1].Name, swappedMaps[1].Id));
        Assert.Equal(("STANDALONE_C", (string?)null), (swappedMaps[2].Name, swappedMaps[2].Id));

        // 3. DescriptionAsName (WinOLS A2L convention)
        KpWriteResult descAsName = KpCodec.Write292(pack, new KpWriteOptions("DescAsName", 0x1000, KpNaming.DescriptionAsName));
        Assert.True(descAsName.IsSuccess, descAsName.Error);
        IReadOnlyList<MapEntry> descMaps = KpCodec.Read(descAsName.Bytes, 0x1000).Pack!.Maps;
        Assert.Equal(("LDRXN", "Boost Target"), (descMaps[0].Name, descMaps[0].Id));
        Assert.Equal(("Ignition timing map", "KFZW"), (descMaps[1].Name, descMaps[1].Id));
        Assert.Equal(("STANDALONE_C", "STANDALONE_C"), (descMaps[2].Name, descMaps[2].Id));
    }

    [Fact]
    public void PreservesDisplayRadixAndKpCommentsOnRoundTrip()
    {
        var pack = new MapPack
        {
            SourceFormat = MapFormat.Kp,
            BinSize = 0x1000,
            Maps =
            [
                MakeScalar(0, 0x10, name: "FuelMap", id: "KF_FUEL", description: "Main fuel map") with { DisplayRadix = 16 },
                MakeScalar(1, 0x20, name: "NoIdMap", id: null, description: "Comment without ID") with { DisplayRadix = 2 },
                MakeScalar(2, 0x30, name: "DecMap", id: "KF_DEC", description: "") with { DisplayRadix = 10 },
            ],
        };

        KpWriteResult written = KpCodec.Write292(pack, new KpWriteOptions("RadixAndComments", 0x1000, KpNaming.AsIs));
        Assert.True(written.IsSuccess, written.Error);

        ReadResult readBack = KpCodec.Read(written.Bytes, binLength: 0x1000);
        Assert.True(readBack.IsSuccess, readBack.Error);
        IReadOnlyList<MapEntry> maps = readBack.Pack!.Maps;

        Assert.Equal(("FuelMap", "KF_FUEL", "Main fuel map", 16), (maps[0].Name, maps[0].Id, maps[0].Description, maps[0].DisplayRadix));
        Assert.Equal(("NoIdMap", (string?)null, "Comment without ID", 2), (maps[1].Name, maps[1].Id, maps[1].Description, maps[1].DisplayRadix));
        Assert.Equal(("DecMap", "KF_DEC", "", 10), (maps[2].Name, maps[2].Id, maps[2].Description, maps[2].DisplayRadix));
    }

    [Fact]
    public void RoundTripsMaxDistinctFoldersWithoutOffByTwoCapFailure()
    {
        const int count = 65_535;
        var maps = new List<MapEntry>(count);
        for (int i = 0; i < count; i++)
            maps.Add(MakeScalar(i, i, name: $"M{i}", folder: $"F{i}"));

        var pack = new MapPack
        {
            SourceFormat = MapFormat.Kp,
            BinSize = 0x20000,
            Maps = maps,
        };

        KpWriteResult written = KpCodec.Write292(pack, new KpWriteOptions("MaxFolders", 0x20000));
        Assert.True(written.IsSuccess, written.Error);
        Assert.Equal(count, written.MapsWritten);
    }

    // VerifyBin positive & negative tests

    [Fact]
    public void VerifyBinChecksEveryCellAndAxisPointAndCatchesMismatches()
    {
        byte[] bin = new byte[0x1000];
        for (int i = 0; i < bin.Length; i++)
            bin[i] = (byte)((i * 37 + 13) & 0xFF);

        // Write known IEEE-754 float values for F32Lo and F32Hi cells & axis
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(0x300, 4), 1.25f);
        BinaryPrimitives.WriteSingleBigEndian(bin.AsSpan(0x310, 4), -42.5f);
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(0x340, 4), 1000.0f);
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(0x344, 4), 2500.0f);
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(0x348, 4), 5000.0f);

        var pack = new MapPack
        {
            SourceFormat = MapFormat.A2l,
            BinSize = (uint)bin.Length,
            Maps =
            [
                new MapEntry
                {
                    Index = 0,
                    Name = "ScalarU32",
                    Id = "S32",
                    Shape = Shape.Scalar,
                    Offset = 0x20,
                    Rows = 1,
                    Cols = 1,
                    Cell = CellType.U32Lo,
                    Signed = true,
                    Scale = new LinearScale(0.0002384185791015625, 0.0),
                },
                new MapEntry
                {
                    Index = 1,
                    Name = "Curve16",
                    Id = "C16",
                    Shape = Shape.Curve,
                    Offset = 0x100,
                    Rows = 1,
                    Cols = 6,
                    Cell = CellType.U16Lo,
                    Signed = true,
                    Scale = new LinearScale(0.01, -5.0),
                    X = new DataAxis(0xE0, CellType.U16Lo, signed: false, count: 6, new LinearScale(0.25, 0.0), name: "rpm"),
                    Y = new IndexAxis(1),
                },
                new MapEntry
                {
                    Index = 2,
                    Name = "ColMajorMap",
                    Id = "M2D",
                    Shape = Shape.Map,
                    Offset = 0x200,
                    Rows = 4,
                    Cols = 6,
                    ColumnMajor = true,
                    Cell = CellType.U16Lo,
                    Signed = false,
                    Scale = new LinearScale(0.5, 10.0),
                    X = new DataAxis(0x1C0, CellType.U16Lo, signed: false, count: 6, new LinearScale(0.25, 0.0), name: "x"),
                    Y = new DataAxis(0x1E0, CellType.U16Lo, signed: true, count: 4, new LinearScale(0.25, 0.0), name: "y"),
                },
                new MapEntry
                {
                    Index = 3,
                    Name = "FloatCurve",
                    Id = "FC",
                    Shape = Shape.Curve,
                    Offset = 0x300,
                    Rows = 1,
                    Cols = 3,
                    Cell = CellType.F32Lo,
                    Signed = false,
                    Scale = LinearScale.Identity,
                    X = new DataAxis(0x340, CellType.F32Lo, signed: false, count: 3, LinearScale.Identity, name: "f_rpm"),
                },
                new MapEntry
                {
                    Index = 4,
                    Name = "FloatBeScalar",
                    Id = "FBE",
                    Shape = Shape.Scalar,
                    Offset = 0x310,
                    Rows = 1,
                    Cols = 1,
                    Cell = CellType.F32Hi,
                    Signed = false,
                    Scale = LinearScale.Identity,
                },
            ],
        };

        KpWriteResult written = KpCodec.Write292(pack, new KpWriteOptions("VerifyBinTest", (uint)bin.Length, VerifyBin: bin));
        Assert.True(written.IsSuccess, written.Error);
        Assert.Equal(5, written.MapsWritten);

        // Confirm read-back values match original BIN values bit-for-bit
        ReadResult back = KpCodec.Read(written.Bytes, bin.Length);
        Assert.True(back.IsSuccess, back.Error);
        for (int i = 0; i < pack.Maps.Count; i++)
        {
            double[] wantVals = pack.Maps[i].TryReadPhysicalValues(bin)!;
            double[] gotVals = back.Pack!.Maps[i].TryReadPhysicalValues(bin)!;
            Assert.Equal(wantVals, gotVals);
        }

        // Negative 1: VerifyBin length mismatch is caught cleanly
        KpWriteResult badBinLen = KpCodec.Write292(pack, new KpWriteOptions("VerifyBinTest", (uint)bin.Length, VerifyBin: bin.AsMemory(0, 0x800)));
        Assert.False(badBinLen.IsSuccess);
        Assert.Contains("does not match", badBinLen.Error!, StringComparison.OrdinalIgnoreCase);

        // Negative 2: Corrupting a byte inside the written KP file's ZIP payload is caught on read-back
        byte[] corruptedKp = written.Bytes.ToArray();
        int zipSig = IndexOf(corruptedKp, "PK\x03\x04"u8);
        Assert.True(zipSig > 0);
        corruptedKp[zipSig + 40] ^= 0xFF;
        ReadResult corruptRead = KpCodec.Read(corruptedKp, bin.Length);
        Assert.False(corruptRead.IsSuccess);

        // Negative 3: Corrupting a BIN byte causes a decoded value mismatch on the affected map
        byte[] mutatedBin = bin.ToArray();
        mutatedBin[0x200] ^= 0x01;
        double[] origMap2 = pack.Maps[2].TryReadPhysicalValues(bin)!;
        double[] mutatedMap2 = back.Pack!.Maps[2].TryReadPhysicalValues(mutatedBin)!;
        Assert.NotEqual(origMap2, mutatedMap2);
    }

    // End-to-end XDF -> KP -> Read -> XDF -> Read pipeline ----

    [Fact]
    public void EndToEndXdfToKpToXdfPreservesMapsAndBinValues()
    {
        byte[] bin = new byte[0x2000];
        for (int i = 0; i < bin.Length; i++)
            bin[i] = (byte)((i * 19 + 7) & 0xFF);

        const string sourceXdf = """
            <XDFFORMAT version="1.80">
              <XDFHEADER>
                <flags>0x1</flags>
                <deftitle>Synthetic XDF</deftitle>
                <BASEOFFSET offset="0" subtract="0" />
                <DEFAULTS datasizeinbits="8" sigdigits="2" outputtype="1" signed="0" lsbfirst="0" float="0" />
                <REGION type="0xFFFFFFFF" startaddress="0x0" size="0x2000" regionflags="0x0" name="Binary File" />
                <CATEGORY index="0x0" name="Ignition" />
                <CATEGORY index="0x1" name="Fuel" />
              </XDFHEADER>
              <XDFCONSTANT uniqueid="0x1">
                <title>Rev Limit</title>
                <description>NMAX</description>
                <CATEGORYMEM index="0" category="1" />
                <EMBEDDEDDATA mmedtypeflags="0x02" mmedaddress="0x100" mmedelementsizebits="16" mmedrowcount="1" mmedmajorstridebits="0" mmedminorstridebits="0" />
                <units>rpm</units>
                <decimalpl>1</decimalpl>
                <MATH equation="0.25*X+0"><VAR id="X" /></MATH>
              </XDFCONSTANT>
              <XDFTABLE uniqueid="0x2" flags="0x0">
                <title>Spark Advance</title>
                <description>KFZW</description>
                <CATEGORYMEM index="0" category="1" />
                <XDFAXIS id="x" uniqueid="0x0">
                  <EMBEDDEDDATA mmedtypeflags="0x02" mmedaddress="0x240" mmedelementsizebits="16" mmedcolcount="3" mmedmajorstridebits="0" mmedminorstridebits="0" />
                  <units>rpm</units>
                  <indexcount>3</indexcount>
                  <decimalpl>0</decimalpl>
                  <embedinfo type="1" />
                  <MATH equation="40*X"><VAR id="X" /></MATH>
                </XDFAXIS>
                <XDFAXIS id="y" uniqueid="0x0">
                  <indexcount>2</indexcount>
                  <LABEL index="0" value="20.5" />
                  <LABEL index="1" value="80.5" />
                  <units>%</units>
                </XDFAXIS>
                <XDFAXIS id="z">
                  <EMBEDDEDDATA mmedtypeflags="0x05" mmedaddress="0x200" mmedelementsizebits="8" mmedrowcount="2" mmedcolcount="3" mmedmajorstridebits="0" mmedminorstridebits="0" />
                  <units>deg</units>
                  <decimalpl>2</decimalpl>
                  <MATH equation="0.75*X"><VAR id="X" /></MATH>
                </XDFAXIS>
              </XDFTABLE>
              <XDFTABLE uniqueid="0x3" flags="0x0">
                <title>Warmup Curve</title>
                <description>WL_CURVE</description>
                <CATEGORYMEM index="0" category="2" />
                <XDFAXIS id="x" uniqueid="0x0">
                  <indexcount>4</indexcount>
                  <LABEL index="0" value="-20" />
                  <LABEL index="1" value="0" />
                  <LABEL index="2" value="40" />
                  <LABEL index="3" value="90" />
                  <units>°C</units>
                </XDFAXIS>
                <XDFAXIS id="y" uniqueid="0x0">
                  <indexcount>1</indexcount>
                  <LABEL index="0" value="0" />
                </XDFAXIS>
                <XDFAXIS id="z">
                  <EMBEDDEDDATA mmedtypeflags="0x02" mmedaddress="0x300" mmedelementsizebits="16" mmedrowcount="1" mmedcolcount="4" mmedmajorstridebits="0" mmedminorstridebits="0" />
                  <units>%</units>
                  <decimalpl>2</decimalpl>
                  <MATH equation="0.01*X+100"><VAR id="X" /></MATH>
                </XDFAXIS>
              </XDFTABLE>
            </XDFFORMAT>
            """;

        // Step 1: XDF -> MapPack
        ReadResult fromXdf1 = XdfCodec.Read(Encoding.UTF8.GetBytes(sourceXdf), bin.Length);
        Assert.True(fromXdf1.IsSuccess, fromXdf1.Error);
        Assert.Equal(3, fromXdf1.Pack!.Maps.Count);

        // Step 2: MapPack -> KP 292 (verified with BIN)
        KpWriteResult toKp = KpCodec.Write292(fromXdf1.Pack, new KpWriteOptions("RoundTripPack", (uint)bin.Length, VerifyBin: bin));
        Assert.True(toKp.IsSuccess, toKp.Error);
        Assert.Equal(3, toKp.MapsWritten);
        Assert.Equal(2, toKp.FreeEditableAxes);
        Assert.Equal(0, toKp.OrdinalFallbackAxes);

        // Step 3: KP 292 -> MapPack
        ReadResult fromKp = KpCodec.Read(toKp.Bytes, bin.Length);
        Assert.True(fromKp.IsSuccess, fromKp.Error);
        Assert.Equal(3, fromKp.Pack!.Maps.Count);

        // Step 4: MapPack -> XDF
        WriteResult toXdf2 = XdfCodec.Write(fromKp.Pack, new XdfWriteOptions
        {
            Title = "RoundTripPack",
            BinSize = (uint)bin.Length,
        });
        Assert.True(toXdf2.IsSuccess, toXdf2.Error);

        // Step 5: XDF -> MapPack and verify full fidelity
        ReadResult fromXdf2 = XdfCodec.Read(toXdf2.Bytes!, bin.Length);
        Assert.True(fromXdf2.IsSuccess, fromXdf2.Error);
        Assert.Equal(3, fromXdf2.Pack!.Maps.Count);

        for (int i = 0; i < 3; i++)
        {
            MapEntry orig = fromXdf1.Pack.Maps[i];
            MapEntry finalMap = fromXdf2.Pack.Maps[i];

            Assert.Equal(orig.Name, finalMap.Name);
            Assert.Equal(orig.Description, finalMap.Description);
            Assert.Equal(orig.Folder, finalMap.Folder);
            Assert.Equal(orig.Shape, finalMap.Shape);
            Assert.Equal(orig.Offset, finalMap.Offset);
            Assert.Equal((orig.Rows, orig.Cols, orig.ColumnMajor), (finalMap.Rows, finalMap.Cols, finalMap.ColumnMajor));
            Assert.Equal((orig.Cell, orig.Signed), (finalMap.Cell, finalMap.Signed));
            Assert.Equal(orig.TryReadPhysicalValues(bin), finalMap.TryReadPhysicalValues(bin));
        }
    }

    // Edge cases

    [Fact]
    public void HandlesEmptyMapListAndRejectsInvalidOptions()
    {
        var emptyPack = new MapPack { SourceFormat = MapFormat.Xdf, BinSize = 0x1000, Maps = [] };

        KpWriteResult emptyRes = KpCodec.Write292(emptyPack, new KpWriteOptions("EmptyPack", 0x1000));
        Assert.True(emptyRes.IsSuccess, emptyRes.Error);
        Assert.Equal(0, emptyRes.MapsWritten);
        Assert.Empty(emptyRes.Skipped);

        ReadResult readEmpty = KpCodec.Read(emptyRes.Bytes, 0x1000);
        Assert.True(readEmpty.IsSuccess, readEmpty.Error);
        Assert.Empty(readEmpty.Pack!.Maps);

        // Empty / whitespace title refused
        Assert.False(KpCodec.Write292(emptyPack, new KpWriteOptions("   ", 0x1000)).IsSuccess);

        // Zero BIN size refused
        Assert.False(KpCodec.Write292(emptyPack, new KpWriteOptions("Pack", 0)).IsSuccess);

        // BIN size > 2 GiB (int.MaxValue) refused cleanly
        KpWriteResult tooBig = KpCodec.Write292(emptyPack, new KpWriteOptions("TooBig", (uint)int.MaxValue + 1u));
        Assert.False(tooBig.IsSuccess);
        Assert.Contains("limit", tooBig.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReplacesNonCp1252CharactersCountsThemAndStillRoundTrips()
    {
        var pack = new MapPack
        {
            SourceFormat = MapFormat.Xdf,
            BinSize = 0x1000,
            Maps =
            [
                new MapEntry
                {
                    Index = 0,
                    Name = "Delta\u0394Map\U0001F600",
                    Id = "ID\0NUL",
                    Folder = "Folder\u2605",
                    Shape = Shape.Scalar,
                    Offset = 0x10,
                    Rows = 1,
                    Cols = 1,
                    Cell = CellType.U8,
                    Signed = false,
                    Scale = LinearScale.Identity,
                    Unit = "µs/€", // valid CP-1252 (0 replacements)
                },
            ],
        };

        // Title also has 1 non-CP-1252 char -> total replaced = 1 (title) + 2 (name) + 1 (id) + 1 (folder) = 5
        KpWriteResult res = KpCodec.Write292(pack, new KpWriteOptions("Pack\u03A9", 0x1000));
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(5, res.ReplacedNonCp1252Chars);

        ReadResult back = KpCodec.Read(res.Bytes, 0x1000);
        Assert.True(back.IsSuccess, back.Error);
        MapEntry m = Assert.Single(back.Pack!.Maps);
        Assert.Equal("Delta?Map?", m.Name);
        Assert.Equal("ID?NUL", m.Id);
        Assert.Equal("Folder?", m.Folder);
        Assert.Equal("µs/€", m.Unit);
    }

    [Fact]
    public void HandlesOneRowTableAndUnsupportedMapsWithoutFailingPack()
    {
        var validTable = new MapEntry
        {
            Index = 0,
            Name = "ValidTable",
            Shape = Shape.Map,
            Offset = 0x200,
            Rows = 2,
            Cols = 4,
            Cell = CellType.U16Lo,
            X = new DataAxis(0x100, CellType.U16Lo, false, 4, LinearScale.Identity),
            Y = new DataAxis(0x120, CellType.U16Lo, false, 2, LinearScale.Identity),
        };

        // 1-row row-major Map WITHOUT stored BIN Y-axis -> skipped cleanly (not RoundtripFailed)
        var oneRowNoDataY = new MapEntry
        {
            Index = 1,
            Name = "OneRowIndexY",
            Shape = Shape.Map,
            Offset = 0x300,
            Rows = 1,
            Cols = 4,
            ColumnMajor = false,
            Cell = CellType.U16Lo,
            X = new DataAxis(0x100, CellType.U16Lo, false, 4, LinearScale.Identity),
            Y = new IndexAxis(1),
        };

        // 1-row row-major Map WITH stored BIN Y-axis -> kept!
        var oneRowWithDataY = new MapEntry
        {
            Index = 2,
            Name = "OneRowDataY",
            Shape = Shape.Map,
            Offset = 0x340,
            Rows = 1,
            Cols = 4,
            ColumnMajor = false,
            Cell = CellType.U16Lo,
            X = new DataAxis(0x100, CellType.U16Lo, false, 4, LinearScale.Identity),
            Y = new DataAxis(0x140, CellType.U16Lo, false, 1, LinearScale.Identity),
        };

        // 1-row Curve WITH stored BIN Y-axis -> skipped (format-292 curve has no row axis)
        var curveWithDataY = new MapEntry
        {
            Index = 3,
            Name = "CurveWithDataY",
            Shape = Shape.Curve,
            Offset = 0x380,
            Rows = 1,
            Cols = 4,
            Cell = CellType.U8,
            X = new IndexAxis(4),
            Y = new DataAxis(0x150, CellType.U8, false, 1, LinearScale.Identity),
        };

        // 1-row Curve with a single label on Y -> kept with a note
        var curveWithLabelY = new MapEntry
        {
            Index = 4,
            Name = "CurveWithLabelY",
            Shape = Shape.Curve,
            Offset = 0x390,
            Rows = 1,
            Cols = 4,
            Cell = CellType.U8,
            X = new IndexAxis(4),
            Y = new LabelAxis(["0"]),
        };

        // Out-of-bounds offset -> skipped
        var outOfBounds = MakeScalar(5, 0xFFF, name: "OobMap", cell: CellType.U16Lo);

        // Reversed DataAxis -> skipped
        var reversedAxis = new MapEntry
        {
            Index = 6,
            Name = "ReversedAxisMap",
            Shape = Shape.Curve,
            Offset = 0x400,
            Rows = 1,
            Cols = 2,
            Cell = CellType.U8,
            X = new DataAxis(0x410, CellType.U8, false, 2, LinearScale.Identity, reverse: true),
        };

        var pack = new MapPack
        {
            SourceFormat = MapFormat.Xdf,
            BinSize = 0x1000,
            Maps = [validTable, oneRowNoDataY, oneRowWithDataY, curveWithDataY, curveWithLabelY, outOfBounds, reversedAxis],
        };

        KpWriteResult res = KpCodec.Write292(pack, new KpWriteOptions("EdgeCases", 0x1000));
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(3, res.MapsWritten);
        Assert.Equal(4, res.Skipped.Count);

        Assert.Contains(res.Skipped, s => s.Name == "OneRowIndexY" && s.Reason.Contains("curve", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(res.Skipped, s => s.Name == "CurveWithDataY" && s.Reason.Contains("row axis", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(res.Skipped, s => s.Name == "OobMap" && s.Reason.Contains("outside", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(res.Skipped, s => s.Name == "ReversedAxisMap" && s.Reason.Contains("backwards", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(res.Notes, n => n.Contains("CurveWithLabelY") && n.Contains("label", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DeduplicatesFolderNamesInFolderTable()
    {
        var pack = new MapPack
        {
            SourceFormat = MapFormat.Xdf,
            BinSize = 0x1000,
            Maps =
            [
                MakeScalar(0, 0x10, name: "M0", folder: "Boost"),
                MakeScalar(1, 0x20, name: "M1", folder: "Boost"),
                MakeScalar(2, 0x30, name: "M2", folder: "Fuel"),
                MakeScalar(3, 0x40, name: "M3", folder: "Boost"),
                MakeScalar(4, 0x50, name: "M4", folder: "Fuel"),
            ],
        };

        KpWriteResult res = KpCodec.Write292(pack, new KpWriteOptions("DedupFolders", 0x1000));
        Assert.True(res.IsSuccess, res.Error);

        // Locate FOLDER_MARK (0x98638811), 0, FOLDER_MARK, count in binary output and verify count == 4 (Hexdump + My maps + Boost + Fuel)
        byte[] folderHeader = [0x11, 0x88, 0x63, 0x98, 0, 0, 0, 0, 0x11, 0x88, 0x63, 0x98];
        int at = IndexOf(res.Bytes, folderHeader);
        Assert.True(at > 0);
        uint folderCount = BinaryPrimitives.ReadUInt32LittleEndian(res.Bytes.AsSpan(at + 12, 4));
        Assert.Equal(4u, folderCount);

        ReadResult back = KpCodec.Read(res.Bytes, 0x1000);
        Assert.True(back.IsSuccess, back.Error);
        Assert.Equal(["Boost", "Boost", "Fuel", "Boost", "Fuel"], back.Pack!.Maps.Select(m => m.Folder).ToArray());
    }

    [Fact]
    public void DeduplicatesFolderNamesAfterCp1252Sanitization()
    {
        var pack = new MapPack
        {
            SourceFormat = MapFormat.Xdf,
            BinSize = 0x1000,
            Maps =
            [
                MakeScalar(0, 0x10, name: "MapAlpha", folder: "Fuel \u03B1"),
                MakeScalar(1, 0x20, name: "MapBeta", folder: "Fuel \u03B2"),
                MakeScalar(2, 0x30, name: "MapQuestion", folder: "Fuel ?"),
                MakeScalar(3, 0x40, name: "MapAlpha2", folder: "Fuel \u03B1"),
            ],
        };

        KpWriteResult res = KpCodec.Write292(pack, new KpWriteOptions("SanitizedFolders", 0x1000));
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(4, res.MapsWritten);
        Assert.Equal(2, res.ReplacedNonCp1252Chars);

        // Folder table must contain only Hexdump, My maps, and one deduplicated "Fuel ?" folder.
        byte[] folderHeader = [0x11, 0x88, 0x63, 0x98, 0, 0, 0, 0, 0x11, 0x88, 0x63, 0x98];
        int at = IndexOf(res.Bytes, folderHeader);
        Assert.True(at > 0);
        uint folderCount = BinaryPrimitives.ReadUInt32LittleEndian(res.Bytes.AsSpan(at + 12, 4));
        Assert.Equal(3u, folderCount);

        ReadResult back = KpCodec.Read(res.Bytes, 0x1000);
        Assert.True(back.IsSuccess, back.Error);
        Assert.Equal(["Fuel ?", "Fuel ?", "Fuel ?", "Fuel ?"], back.Pack!.Maps.Select(m => m.Folder).ToArray());
    }

    [Fact]
    public void NormalizesColumnMajorOnScalarAndCurve()
    {
        byte[] bin = new byte[0x1000];
        for (int i = 0; i < bin.Length; i++)
            bin[i] = (byte)((i * 29 + 5) & 0xFF);

        var pack = new MapPack
        {
            SourceFormat = MapFormat.Xdf,
            BinSize = (uint)bin.Length,
            Maps =
            [
                new MapEntry
                {
                    Index = 0,
                    Name = "ColMajorScalar",
                    Shape = Shape.Scalar,
                    Offset = 0x20,
                    Rows = 1,
                    Cols = 1,
                    ColumnMajor = true,
                    Cell = CellType.U16Lo,
                    Scale = new LinearScale(0.5, 1.0),
                },
                new MapEntry
                {
                    Index = 1,
                    Name = "ColMajorCurve",
                    Shape = Shape.Curve,
                    Offset = 0x40,
                    Rows = 1,
                    Cols = 4,
                    ColumnMajor = true,
                    Cell = CellType.U8,
                    Scale = LinearScale.Identity,
                    X = new IndexAxis(4),
                },
            ],
        };

        KpWriteResult res = KpCodec.Write292(pack, new KpWriteOptions("ColMajor1D", (uint)bin.Length, VerifyBin: bin));
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(2, res.MapsWritten);
        Assert.Empty(res.Skipped);

        ReadResult back = KpCodec.Read(res.Bytes, bin.Length);
        Assert.True(back.IsSuccess, back.Error);
        Assert.All(back.Pack!.Maps, m => Assert.False(m.ColumnMajor));
        for (int i = 0; i < pack.Maps.Count; i++)
            Assert.Equal(pack.Maps[i].TryReadPhysicalValues(bin), back.Pack.Maps[i].TryReadPhysicalValues(bin));
    }

    [Fact]
    public void SkipsScalarWithDataOrLabelAxisWithoutFailingPack()
    {
        var pack = new MapPack
        {
            SourceFormat = MapFormat.Xdf,
            BinSize = 0x1000,
            Maps =
            [
                MakeScalar(0, 0x10, name: "PlainScalar"),
                new MapEntry
                {
                    Index = 1,
                    Name = "ScalarWithIndexAxis",
                    Shape = Shape.Scalar,
                    Offset = 0x20,
                    Rows = 1,
                    Cols = 1,
                    Cell = CellType.U8,
                    Scale = LinearScale.Identity,
                    X = new IndexAxis(1),
                    Y = new IndexAxis(1),
                },
                new MapEntry
                {
                    Index = 2,
                    Name = "ScalarWithDataAxisX",
                    Shape = Shape.Scalar,
                    Offset = 0x30,
                    Rows = 1,
                    Cols = 1,
                    Cell = CellType.U8,
                    Scale = LinearScale.Identity,
                    X = new DataAxis(0x100, CellType.U8, signed: false, count: 1, LinearScale.Identity),
                },
                new MapEntry
                {
                    Index = 3,
                    Name = "ScalarWithLabelAxisY",
                    Shape = Shape.Scalar,
                    Offset = 0x40,
                    Rows = 1,
                    Cols = 1,
                    Cell = CellType.U8,
                    Scale = LinearScale.Identity,
                    Y = new LabelAxis(["100"]),
                },
            ],
        };

        KpWriteResult res = KpCodec.Write292(pack, new KpWriteOptions("ScalarAxes", 0x1000));
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(2, res.MapsWritten);
        Assert.Equal(2, res.Skipped.Count);
        Assert.Contains(res.Skipped, s => s.Name == "ScalarWithDataAxisX" && s.Reason.Contains("no axes", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(res.Skipped, s => s.Name == "ScalarWithLabelAxisY" && s.Reason.Contains("no axes", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void IgnoresLabelAxisNumericValuesWhenCountDiffersFromLabels()
    {
        var pack = new MapPack
        {
            SourceFormat = MapFormat.Xdf,
            BinSize = 0x1000,
            Maps =
            [
                new MapEntry
                {
                    Index = 0,
                    Name = "ShortNumericValues",
                    Shape = Shape.Curve,
                    Offset = 0x100,
                    Rows = 1,
                    Cols = 3,
                    Cell = CellType.U8,
                    Scale = LinearScale.Identity,
                    X = new LabelAxis(["10", "20", "30"], unit: "rpm", numericValues: [999.0]),
                },
                new MapEntry
                {
                    Index = 1,
                    Name = "ShortNaNNumericValues",
                    Shape = Shape.Curve,
                    Offset = 0x120,
                    Rows = 1,
                    Cols = 3,
                    Cell = CellType.U8,
                    Scale = LinearScale.Identity,
                    X = new LabelAxis(["10", "20", "30"], unit: "rpm", numericValues: [double.NaN]),
                },
                new MapEntry
                {
                    Index = 2,
                    Name = "LongNumericValues",
                    Shape = Shape.Curve,
                    Offset = 0x140,
                    Rows = 1,
                    Cols = 3,
                    Cell = CellType.U8,
                    Scale = LinearScale.Identity,
                    X = new LabelAxis(["10", "20", "30"], unit: "rpm", numericValues: [999.0, 888.0, 777.0, 666.0]),
                },
            ],
        };

        KpWriteResult res = KpCodec.Write292(pack, new KpWriteOptions("MismatchedNumericValues", 0x1000));
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(3, res.MapsWritten);
        Assert.Equal(3, res.FreeEditableAxes);

        ReadResult back = KpCodec.Read(res.Bytes, 0x1000);
        Assert.True(back.IsSuccess, back.Error);
        foreach (MapEntry map in back.Pack!.Maps)
        {
            LabelAxis lx = Assert.IsType<LabelAxis>(map.X);
            Assert.Equal(["10", "20", "30"], lx.Labels);
        }
    }

    [Fact]
    public void BuildDisplayRangesPreservesValidBoundWhenOppositeBoundOverflows()
    {
        // Large finite Max with fractional factor overflows raw Hi to +Infinity; valid Min must still be preserved.
        var u16Ranges = Kp292Writer.BuildDisplayRanges(
            CellType.U16Lo, signed: false, min: 10.0, max: 1e308, new LinearScale(0.01, 0.0));
        Assert.Equal((1000L, 65_535L), u16Ranges[1]);

        // Negative scale factor flips raw order before clamping.
        var negFactorRanges = Kp292Writer.BuildDisplayRanges(
            CellType.U16Lo, signed: false, min: -10.0, max: 1e308, new LinearScale(-0.01, 0.0));
        Assert.Equal((0L, 1000L), negFactorRanges[1]);

        // F32Lo unsigned still allows negative raw values down to -2^31 and clamps high values to 2^32 - 1.
        var f32Ranges = Kp292Writer.BuildDisplayRanges(
            CellType.F32Lo, signed: false, min: -100.0, max: 1e10, LinearScale.Identity);
        Assert.Equal((-100L, 4_294_967_295L), f32Ranges[2]);
    }

    [Fact]
    public void RejectsOverLengthTitleUpfrontWithClearError()
    {
        var pack = new MapPack { SourceFormat = MapFormat.Xdf, BinSize = 0x1000, Maps = [] };

        // 65,533 CP-1252 bytes + ".kp" (3 bytes) = 65,536 bytes (exact format-292 header limit).
        KpWriteResult atLimit = KpCodec.Write292(pack, new KpWriteOptions(new string('A', 65_533), 0x1000));
        Assert.True(atLimit.IsSuccess, atLimit.Error);

        // 65,534 CP-1252 bytes + ".kp" = 65,537 bytes -> rejected upfront.
        KpWriteResult overLimit = KpCodec.Write292(pack, new KpWriteOptions(new string('A', 65_534), 0x1000));
        Assert.False(overLimit.IsSuccess);
        Assert.Contains("title", overLimit.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("65536", overLimit.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain("This is not a WinOLS map pack", overLimit.Error!, StringComparison.OrdinalIgnoreCase);

        // Title already ending with .kp counts its exact length without adding a second suffix.
        KpWriteResult kpAtLimit = KpCodec.Write292(pack, new KpWriteOptions(new string('A', 65_533) + ".kp", 0x1000));
        Assert.True(kpAtLimit.IsSuccess, kpAtLimit.Error);

        KpWriteResult kpOverLimit = KpCodec.Write292(pack, new KpWriteOptions(new string('A', 65_534) + ".kp", 0x1000));
        Assert.False(kpOverLimit.IsSuccess);
        Assert.Contains("title", kpOverLimit.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SkipsUndefinedShapeEnumWhileKeepingValidSiblings()
    {
        var pack = new MapPack
        {
            SourceFormat = MapFormat.Xdf,
            BinSize = 0x1000,
            Maps =
            [
                MakeScalar(0, 0x10, name: "ValidScalar"),
                MakeScalar(1, 0x20, name: "BadShape") with { Shape = (Shape)99 },
            ],
        };

        KpWriteResult res = KpCodec.Write292(pack, new KpWriteOptions("UndefinedShape", 0x1000));
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(1, res.MapsWritten);
        SkippedItem skipped = Assert.Single(res.Skipped);
        Assert.Equal("BadShape", skipped.Name);
        Assert.Contains("unsupported shape", skipped.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SwapIfIdPresentFallsBackToDescriptionWhenIdIsWhitespace()
    {
        var pack = new MapPack
        {
            SourceFormat = MapFormat.A2l,
            BinSize = 0x1000,
            Maps =
            [
                MakeScalar(0, 0x10, name: "KFZW", id: "   ", description: "Ignition timing"),
            ],
        };

        KpWriteResult res = KpCodec.Write292(pack, new KpWriteOptions("WhitespaceId", 0x1000, KpNaming.SwapIfIdPresent));
        Assert.True(res.IsSuccess, res.Error);

        ReadResult back = KpCodec.Read(res.Bytes, 0x1000);
        Assert.True(back.IsSuccess, back.Error);
        MapEntry m = Assert.Single(back.Pack!.Maps);
        Assert.Equal(("Ignition timing", "KFZW", ""), (m.Name, m.Id, m.Description));
    }

    [Fact]
    public void RejectsFloat32UnderflowInLabelAxisInsteadOfAcceptingZeros()
    {
        var pack = new MapPack
        {
            SourceFormat = MapFormat.Xdf,
            BinSize = 0x1000,
            Maps =
            [
                new MapEntry
                {
                    Index = 0,
                    Name = "UnderflowCurve",
                    Shape = Shape.Curve,
                    Offset = 0x100,
                    Rows = 1,
                    Cols = 2,
                    Cell = CellType.U8,
                    Scale = LinearScale.Identity,
                    X = new LabelAxis(["1e-50", "2e-50"], unit: "s", name: "Tiny"),
                },
            ],
        };

        // 1e-50 underflows to 0.0f in float32, so the writer falls back to ordinal rather than writing [0, 0].
        KpWriteResult res = KpCodec.Write292(pack, new KpWriteOptions("UnderflowAxis", 0x1000));
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(0, res.FreeEditableAxes);
        Assert.Equal(1, res.OrdinalFallbackAxes);

        ReadResult back = KpCodec.Read(res.Bytes, 0x1000);
        Assert.True(back.IsSuccess, back.Error);
        IndexAxis ix = Assert.IsType<IndexAxis>(Assert.Single(back.Pack!.Maps).X);
        Assert.Equal((2, "Tiny"), (ix.Count, ix.Name));

        // Direct verifier check also rejects non-zero -> 0 underflow when comparing LabelAxes.
        var want = new LabelAxis(["1e-50", "2e-50"], unit: "s", name: "Tiny");
        var gotZeros = new LabelAxis(["0", "0"], unit: "s", numericValues: [0.0, 0.0], name: "Tiny");
        Assert.False(Kp292Verifier.TryVerifyAxisEq("UnderflowCurve", "X", Shape.Curve, want, gotZeros, 2, false, default, out string? error));
        Assert.NotNull(error);
    }

    [Fact]
    public void VerifierRejectsAxisMetadataAndShapeMismatches()
    {
        var dataWant = new DataAxis(0x100, CellType.U16Lo, signed: false, count: 4, LinearScale.Identity, unit: "rpm", decimals: 1, name: "Speed");
        Assert.True(Kp292Verifier.TryVerifyAxisEq("M", "X", Shape.Curve, dataWant, dataWant, 4, false, default, out _));

        Assert.False(Kp292Verifier.TryVerifyAxisEq("M", "X", Shape.Curve, dataWant, dataWant with { Name = "Other" }, 4, false, default, out _));
        Assert.False(Kp292Verifier.TryVerifyAxisEq("M", "X", Shape.Curve, dataWant, dataWant with { Unit = "km/h" }, 4, false, default, out _));
        Assert.False(Kp292Verifier.TryVerifyAxisEq("M", "X", Shape.Curve, dataWant, dataWant with { Decimals = 3 }, 4, false, default, out _));

        var labelWant = new LabelAxis(["10", "20"], unit: "%", name: "Load");
        var labelGot = new LabelAxis(["10", "20"], unit: "%", numericValues: [10.0, 20.0], name: "Load");
        Assert.True(Kp292Verifier.TryVerifyAxisEq("M", "X", Shape.Map, labelWant, labelGot, 2, false, default, out _));
        Assert.False(Kp292Verifier.TryVerifyAxisEq("M", "X", Shape.Map, labelWant, labelGot with { Name = "Other" }, 2, false, default, out _));
        Assert.False(Kp292Verifier.TryVerifyAxisEq("M", "X", Shape.Map, labelWant, labelGot with { Unit = "deg" }, 2, false, default, out _));

        var indexWant = new IndexAxis(3, name: "Col");
        Assert.True(Kp292Verifier.TryVerifyAxisEq("M", "X", Shape.Curve, indexWant, new IndexAxis(3, name: "Col"), 3, false, default, out _));
        Assert.False(Kp292Verifier.TryVerifyAxisEq("M", "X", Shape.Curve, indexWant, new IndexAxis(3, name: "Other"), 3, false, default, out _));

        // Shape-specific fallback arms reject scalar/non-scalar confusion.
        Assert.False(Kp292Verifier.TryVerifyAxisEq("M", "X", Shape.Scalar, null, new IndexAxis(1), 1, false, default, out _));
        Assert.False(Kp292Verifier.TryVerifyAxisEq("M", "X", Shape.Curve, new IndexAxis(1), null, 1, false, default, out _));
        Assert.True(Kp292Verifier.TryVerifyAxisEq("M", "X", Shape.Scalar, new IndexAxis(1), null, 1, false, default, out _));
    }

    [Fact]
    public void ByteBufThrowsImmediatelyOnCapacityOverflow()
    {
        var buf = new ByteBuf(64);
        buf.WriteU8(1);

        Assert.Throws<InvalidOperationException>(() => buf.WriteZeros(int.MaxValue));
        Assert.Equal(1, buf.Length);
    }

    // Optional local real-file cross-check (set MAPPACK_FIXTURES_DIR to run)

    [Fact]
    public void OptionalLocalXdfToKpRoundTripCheck()
    {
        string? fixturesDir = Environment.GetEnvironmentVariable("MAPPACK_FIXTURES_DIR");
        if (string.IsNullOrWhiteSpace(fixturesDir) || !Directory.Exists(fixturesDir))
            return;

        var enumOpts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MatchCasing = MatchCasing.CaseInsensitive,
        };

        foreach (string xdfPath in Directory.EnumerateFiles(fixturesDir, "*.xdf", enumOpts))
        {
            string? binPath = FindMatchingBin(xdfPath);
            byte[]? binBytes = binPath is not null ? File.ReadAllBytes(binPath) : null;

            ReadResult parsed = XdfCodec.Read(File.ReadAllBytes(xdfPath), binBytes?.Length);
            Assert.True(parsed.IsSuccess, $"Failed reading {xdfPath}: {parsed.Error}");
            Assert.NotNull(parsed.Pack);
            Assert.NotEmpty(parsed.Pack!.Maps);

            uint? binSize = binBytes is not null ? (uint)binBytes.Length : parsed.Pack.BinSize;
            if (binSize is null)
                continue;

            KpWriteResult written = KpCodec.Write292(
                parsed.Pack,
                new KpWriteOptions(Path.GetFileNameWithoutExtension(xdfPath), binSize.Value, KpNaming.AsIs, binBytes));
            Assert.True(written.IsSuccess, $"Failed writing KP for {xdfPath}: {written.Error}");

            ReadResult readBack = KpCodec.Read(written.Bytes, (int)binSize.Value);
            Assert.True(readBack.IsSuccess, $"Failed reading back KP for {xdfPath}: {readBack.Error}");
            Assert.Equal(written.MapsWritten, readBack.Pack!.Maps.Count);
        }
    }

    private static string? FindMatchingBin(string mapPackPath)
    {
        foreach (string ext in (ReadOnlySpan<string>)[".bin", ".ori"])
        {
            string sibling = Path.ChangeExtension(mapPackPath, ext);
            if (File.Exists(sibling))
                return sibling;
        }

        string? dir = Path.GetDirectoryName(mapPackPath);
        if (string.IsNullOrEmpty(dir))
            return null;

        string[] candidates = Directory.EnumerateFiles(dir)
            .Where(p => Path.GetExtension(p).Equals(".bin", StringComparison.OrdinalIgnoreCase) ||
                        Path.GetExtension(p).Equals(".ori", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        return candidates.Length == 1 ? candidates[0] : null;
    }

    // Helpers

    private static MapEntry MakeScalar(
        int index,
        int offset,
        string name = "V",
        string? id = null,
        string description = "",
        string? folder = null,
        CellType cell = CellType.U8) =>
        new()
        {
            Index = index,
            Name = name,
            Id = id,
            Description = description,
            Folder = folder,
            Shape = Shape.Scalar,
            Offset = offset,
            Rows = 1,
            Cols = 1,
            Cell = cell,
            Signed = false,
            Scale = LinearScale.Identity,
        };

    private static int IndexOf(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle)
    {
        for (int i = 0; i <= haystack.Length - needle.Length; i++)
        {
            if (haystack.Slice(i, needle.Length).SequenceEqual(needle))
                return i;
        }
        return -1;
    }
}
