using System.Buffers.Binary;
using System.Text;
using MapPackCore;

namespace MapPackCore.Tests;

public class XdfCodecTests
{
    static XdfCodecTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    // CellType & MapPackModel decoding

    [Fact]
    public void CellTypeReadsAllIntegerAndFloatVariantsWithBoundsChecks()
    {
        byte[] bin = new byte[16];
        // 0..1: U16Hi / U16Lo
        bin[0] = 0x12;
        bin[1] = 0x34;
        // 2..3: signed U16 (-2 BE = 0xFFFE)
        bin[2] = 0xFF;
        bin[3] = 0xFE;
        // 4..7: U32Hi / U32Lo (0x80000001)
        bin[4] = 0x80;
        bin[5] = 0x00;
        bin[6] = 0x00;
        bin[7] = 0x01;
        // 8..11: F32Hi (-12.5f)
        BinaryPrimitives.WriteSingleBigEndian(bin.AsSpan(8, 4), -12.5f);
        // 12..15: F32Lo (14.7f)
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(12, 4), 14.7f);

        Assert.True(CellType.U8.TryReadRaw(bin, 2, signed: false, out double u8u));
        Assert.Equal(255.0, u8u);
        Assert.True(CellType.U8.TryReadRaw(bin, 2, signed: true, out double u8s));
        Assert.Equal(-1.0, u8s);

        Assert.True(CellType.U16Hi.TryReadRaw(bin, 0, signed: false, out double u16hi));
        Assert.Equal(0x1234, u16hi);
        Assert.True(CellType.U16Lo.TryReadRaw(bin, 0, signed: false, out double u16lo));
        Assert.Equal(0x3412, u16lo);

        Assert.True(CellType.U16Hi.TryReadRaw(bin, 2, signed: true, out double s16hi));
        Assert.Equal(-2.0, s16hi);
        Assert.True(CellType.U16Lo.TryReadRaw(bin, 2, signed: true, out double s16lo));
        Assert.Equal(-257.0, s16lo);

        Assert.True(CellType.U32Hi.TryReadRaw(bin, 4, signed: true, out double s32hi));
        Assert.Equal(-2_147_483_647.0, s32hi);
        Assert.True(CellType.U32Lo.TryReadRaw(bin, 4, signed: false, out double u32lo));
        Assert.Equal(0x0100_0080, u32lo);

        // Verify 32-bit unsigned max preserves full precision (not rounded through float)
        byte[] u32MaxBytes = [0xFF, 0xFF, 0xFF, 0xFF];
        Assert.True(CellType.U32Lo.TryReadRaw(u32MaxBytes, 0, signed: false, out double u32Max));
        Assert.Equal(4_294_967_295.0, u32Max);

        Assert.True(CellType.F32Hi.TryReadRaw(bin, 8, signed: true, out double f32hi));
        Assert.Equal(-12.5, f32hi, precision: 5);
        Assert.True(CellType.F32Lo.TryReadRaw(bin, 12, signed: false, out double f32lo));
        Assert.Equal(14.7f, f32lo, precision: 5);

        // Out-of-bounds and negative offsets fail cleanly
        Assert.False(CellType.U16Hi.TryReadRaw(bin, 15, signed: false, out _));
        Assert.False(CellType.F32Lo.TryReadRaw(bin, 13, signed: true, out _));
        Assert.False(CellType.U8.TryReadRaw(bin, -1, signed: false, out _));

        // Metadata helpers
        Assert.Equal(1, CellType.U8.ByteSize());
        Assert.Equal(2, CellType.U16Lo.ByteSize());
        Assert.Equal(4, CellType.F32Hi.ByteSize());
        Assert.True(CellType.U16Lo.IsLittleEndian());
        Assert.True(CellType.U32Lo.IsLittleEndian());
        Assert.True(CellType.F32Lo.IsLittleEndian());
        Assert.False(CellType.F32Hi.IsLittleEndian());
        Assert.True(CellType.F32Hi.IsFloat());
        Assert.True(CellType.F32Lo.IsFloat());
        Assert.False(CellType.U32Lo.IsFloat());

        Assert.Equal((0.0, 255.0), CellType.U8.RawRange(false));
        Assert.Equal((-32768.0, 32767.0), CellType.U16Lo.RawRange(true));
        Assert.Equal((0.0, 4_294_967_295.0), CellType.U32Hi.RawRange(false));
        Assert.Equal((-117.5, 10.0), new LinearScale(-0.5, 10.0).Range(CellType.U8, false));
        Assert.False(new LinearScale(1e306, 0.0).HasFiniteRange(CellType.U16Lo, false));
    }

    [Fact]
    public void FullRoundTripCoversShapesCellTypesAxesCategoriesAndScales()
    {
        var pack = new MapPack
        {
            SourceFormat = MapFormat.Xdf,
            FormatDetail = "XDF 1.80",
            BinSize = 0x10000,
            Maps =
            [
                new MapEntry
                {
                    Index = 0,
                    Name = "RevLimit",
                    Description = "NMAX",
                    Folder = "Limiters",
                    Shape = Shape.Scalar,
                    Offset = 0x100,
                    Rows = 1,
                    Cols = 1,
                    Cell = CellType.U16Lo,
                    Signed = false,
                    Scale = new LinearScale(0.25, 0.0),
                    Unit = "rpm",
                    Decimals = 1,
                    Min = 0,
                    Max = 8000,
                },
                new MapEntry
                {
                    Index = 1,
                    Name = "TempOffset",
                    Description = "Signed 8-bit scalar",
                    Folder = "Fuel",
                    Shape = Shape.Scalar,
                    Offset = 0x120,
                    Rows = 1,
                    Cols = 1,
                    Cell = CellType.U8,
                    Signed = true,
                    Scale = new LinearScale(0.75, -48.0),
                    Unit = "degC",
                    Decimals = 2,
                    Min = -48,
                    Max = 140,
                },
                new MapEntry
                {
                    Index = 2,
                    Name = "FloatScalarHi",
                    Shape = Shape.Scalar,
                    Offset = 0x140,
                    Rows = 1,
                    Cols = 1,
                    Cell = CellType.F32Hi,
                    Signed = true,
                    Scale = new LinearScale(1.0, 0.0),
                    Unit = "bar",
                    Decimals = 3,
                    Min = -1.0,
                    Max = 5.0,
                },
                new MapEntry
                {
                    Index = 3,
                    Name = "FloatScalarLo",
                    Shape = Shape.Scalar,
                    Offset = 0x144,
                    Rows = 1,
                    Cols = 1,
                    Cell = CellType.F32Lo,
                    Signed = false,
                    Scale = new LinearScale(2.0, -1.5),
                    Unit = "lambda",
                    Decimals = 4,
                    Min = 0.5,
                    Max = 2.0,
                },
                new MapEntry
                {
                    Index = 4,
                    Name = "BoostCurve",
                    Description = "1D curve with DataAxis",
                    Folder = "Boost",
                    Shape = Shape.Curve,
                    Offset = 0x200,
                    Rows = 1,
                    Cols = 4,
                    ColumnMajor = false,
                    Cell = CellType.U16Hi,
                    Signed = false,
                    Scale = new LinearScale(0.01, 0.0),
                    Unit = "mbar",
                    Decimals = 2,
                    X = new DataAxis(0x280, CellType.U16Lo, false, 4, new LinearScale(40.0, 0.0), "rpm", 0),
                    Y = new IndexAxis(1),
                },
                new MapEntry
                {
                    Index = 5,
                    Name = "IgnMapColMajor",
                    Description = "2D column-major map with DataAxis + LabelAxis",
                    Folder = "Ignition",
                    Shape = Shape.Map,
                    Offset = 0x300,
                    Rows = 2,
                    Cols = 3,
                    ColumnMajor = true,
                    Cell = CellType.U32Hi,
                    Signed = true,
                    Scale = new LinearScale(0.75, -22.5),
                    Unit = "deg",
                    Decimals = 2,
                    X = new DataAxis(0x380, CellType.U8, false, 3, new LinearScale(10.0, 0.0), "%", 1),
                    Y = new LabelAxis(["1000", "2000"], "rpm", [1000.0, 2000.0]),
                },
                new MapEntry
                {
                    Index = 6,
                    Name = "FuelMapRowMajor",
                    Description = "2D row-major U32Lo map with IndexAxis & text LabelAxis",
                    Folder = "Fuel",
                    Shape = Shape.Map,
                    Offset = 0x400,
                    Rows = 2,
                    Cols = 2,
                    ColumnMajor = false,
                    Cell = CellType.U32Lo,
                    Signed = false,
                    Scale = new LinearScale(0.001, 1.0),
                    Unit = "ms",
                    Decimals = 3,
                    X = new IndexAxis(2),
                    Y = new LabelAxis(["Low", "High"], "mode"),
                },
                new MapEntry
                {
                    Index = 7,
                    Name = "OneRowWithStoredY",
                    Shape = Shape.Map,
                    Offset = 0x500,
                    Rows = 1,
                    Cols = 3,
                    ColumnMajor = false,
                    Cell = CellType.U8,
                    Signed = false,
                    Scale = LinearScale.Identity,
                    X = new DataAxis(0x520, CellType.U8, false, 3, LinearScale.Identity),
                    Y = new DataAxis(0x530, CellType.U8, false, 1, LinearScale.Identity),
                },
                new MapEntry
                {
                    Index = 8,
                    Name = "ScaledIndexCurve",
                    Shape = Shape.Curve,
                    Offset = 0x600,
                    Rows = 1,
                    Cols = 4,
                    ColumnMajor = false,
                    Cell = CellType.U8,
                    Signed = false,
                    Scale = LinearScale.Identity,
                    X = new IndexAxis(4, new LinearScale(100.0, 500.0), "rpm", 1),
                    Y = new IndexAxis(1),
                },
            ],
        };

        WriteResult written = XdfCodec.Write(pack, new XdfWriteOptions
        {
            Title = "TestPack",
            Description = "Round-trip verification",
            BinSize = 0x10000,
        });

        Assert.True(written.IsSuccess, written.Error);
        Assert.NotNull(written.Bytes);
        Assert.Empty(written.Skipped);

        ReadResult readBack = XdfCodec.Read(written.Bytes!, binLength: 0x10000);
        Assert.True(readBack.IsSuccess, readBack.Error);
        Assert.NotNull(readBack.Pack);
        Assert.Empty(readBack.Skipped);
        Assert.Equal("XDF 1.80", readBack.Pack!.FormatDetail);
        Assert.Equal(0x10000u, readBack.Pack.BinSize);
        Assert.Equal(pack.Maps.Count, readBack.Pack.Maps.Count);

        // Verify scalar U16Lo
        MapEntry m0 = readBack.Pack.Maps[0];
        Assert.Equal(Shape.Scalar, m0.Shape);
        Assert.Equal("RevLimit", m0.Name);
        Assert.Equal("NMAX", m0.Description);
        Assert.Equal("Limiters", m0.Folder);
        Assert.Equal(0x100, m0.Offset);
        Assert.Equal(CellType.U16Lo, m0.Cell);
        Assert.False(m0.Signed);
        Assert.Equal(new LinearScale(0.25, 0.0), m0.Scale);
        Assert.Equal("rpm", m0.Unit);
        Assert.Equal(1, m0.Decimals);
        Assert.Equal(0.0, m0.Min);
        Assert.Equal(8000.0, m0.Max);

        // Verify signed U8 scalar
        MapEntry m1 = readBack.Pack.Maps[1];
        Assert.Equal(CellType.U8, m1.Cell);
        Assert.True(m1.Signed);
        Assert.Equal(new LinearScale(0.75, -48.0), m1.Scale);

        // Verify IEEE-754 float scalars (BE & LE)
        MapEntry m2 = readBack.Pack.Maps[2];
        Assert.Equal(CellType.F32Hi, m2.Cell);
        Assert.True(m2.Signed);
        MapEntry m3 = readBack.Pack.Maps[3];
        Assert.Equal(CellType.F32Lo, m3.Cell);
        Assert.False(m3.Signed);
        Assert.Equal(new LinearScale(2.0, -1.5), m3.Scale);

        // Verify 1D curve with DataAxis
        MapEntry m4 = readBack.Pack.Maps[4];
        Assert.Equal(Shape.Curve, m4.Shape);
        Assert.Equal(1, m4.Rows);
        Assert.Equal(4, m4.Cols);
        Assert.False(m4.ColumnMajor);
        DataAxis x4 = Assert.IsType<DataAxis>(m4.X);
        Assert.Equal(0x280, x4.Offset);
        Assert.Equal(CellType.U16Lo, x4.Cell);
        Assert.Equal(4, x4.Count);
        Assert.Equal(new LinearScale(40.0, 0.0), x4.Scale);
        Assert.Equal("rpm", x4.Unit);
        Assert.IsType<IndexAxis>(m4.Y);

        // Verify 2D column-major map with DataAxis + numeric LabelAxis
        MapEntry m5 = readBack.Pack.Maps[5];
        Assert.Equal(Shape.Map, m5.Shape);
        Assert.True(m5.ColumnMajor);
        Assert.Equal(CellType.U32Hi, m5.Cell);
        Assert.True(m5.Signed);
        LabelAxis y5 = Assert.IsType<LabelAxis>(m5.Y);
        Assert.Equal(["1000", "2000"], y5.Labels);
        Assert.Equal("rpm", y5.Unit);
        Assert.NotNull(y5.NumericValues);
        Assert.Equal([1000.0, 2000.0], y5.NumericValues!);

        // Verify 2D row-major U32Lo map with plain IndexAxis & text LabelAxis
        MapEntry m6 = readBack.Pack.Maps[6];
        Assert.Equal(Shape.Map, m6.Shape);
        Assert.False(m6.ColumnMajor);
        Assert.Equal(CellType.U32Lo, m6.Cell);
        IndexAxis x6 = Assert.IsType<IndexAxis>(m6.X);
        Assert.Equal(2, x6.Count);
        Assert.Null(x6.Scale);
        LabelAxis y6 = Assert.IsType<LabelAxis>(m6.Y);
        Assert.Equal(["Low", "High"], y6.Labels);
        Assert.Null(y6.NumericValues);

        // Verify 1-row table with stored Y DataAxis stays Shape.Map
        MapEntry m7 = readBack.Pack.Maps[7];
        Assert.Equal(Shape.Map, m7.Shape);
        Assert.IsType<DataAxis>(m7.Y);

        // Verify scaled IndexAxis round-trips
        MapEntry m8 = readBack.Pack.Maps[8];
        IndexAxis x8 = Assert.IsType<IndexAxis>(m8.X);
        Assert.Equal(4, x8.Count);
        Assert.Equal(new LinearScale(100.0, 500.0), x8.Scale);
        Assert.Equal("rpm", x8.Unit);
        Assert.Equal(1, x8.Decimals);
    }

    [Fact]
    public void WriteWithVerifyBinValidatesDataAxesAndFallsBackCleanly()
    {
        byte[] bin = new byte[0x200];
        // Valid 3-point U16Lo axis at 0x100: [100, 200, 300]
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x100, 2), 100);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x102, 2), 200);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x104, 2), 300);

        var pack = new MapPack
        {
            SourceFormat = MapFormat.A2l,
            BinSize = (uint)bin.Length,
            Maps =
            [
                new MapEntry
                {
                    Index = 0,
                    Name = "ReversedAxisCurve",
                    Shape = Shape.Curve,
                    Offset = 0x20,
                    Rows = 1,
                    Cols = 3,
                    Cell = CellType.U8,
                    X = new DataAxis(0x100, CellType.U16Lo, false, 3, new LinearScale(10.0, 0.0), "rpm", 0, reverse: true),
                    Y = new IndexAxis(1),
                },
                new MapEntry
                {
                    Index = 1,
                    Name = "OutOfBoundsAxisCurve",
                    Shape = Shape.Curve,
                    Offset = 0x30,
                    Rows = 1,
                    Cols = 3,
                    Cell = CellType.U8,
                    X = new DataAxis(0x300, CellType.U16Lo, false, 3, LinearScale.Identity),
                    Y = new IndexAxis(1),
                },
            ],
        };

        WriteResult written = XdfCodec.Write(pack, new XdfWriteOptions
        {
            Title = "VerifyBinTest",
            BinSize = (uint)bin.Length,
            VerifyBin = bin,
        });

        Assert.True(written.IsSuccess, written.Error);
        Assert.Equal(2, written.Notes.Count);

        ReadResult readBack = XdfCodec.Read(written.Bytes!, bin.Length);
        Assert.True(readBack.IsSuccess, readBack.Error);

        // Reversed axis emitted as fixed labels in reversed physical order: 3000, 2000, 1000
        LabelAxis revX = Assert.IsType<LabelAxis>(readBack.Pack!.Maps[0].X);
        Assert.Equal(["3000", "2000", "1000"], revX.Labels);

        // Out-of-bounds axis fell back to IndexAxis
        IndexAxis fallbackX = Assert.IsType<IndexAxis>(readBack.Pack.Maps[1].X);
        Assert.Equal(3, fallbackX.Count);
    }

    [Fact]
    public void PreservesFractionalBreakpointsWhenEmittingReversedOrReciprocalAxesWithZeroDecimals()
    {
        byte[] bin = new byte[0x1000];
        BinaryPrimitives.WriteInt16LittleEndian(bin.AsSpan(0x200, 2), -10); // -0.10
        BinaryPrimitives.WriteInt16LittleEndian(bin.AsSpan(0x202, 2), 25);  //  0.25
        BinaryPrimitives.WriteInt16LittleEndian(bin.AsSpan(0x204, 2), 50);  //  0.50
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x220, 2), 2);  // 1/2 = 0.5
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x222, 2), 4);  // 1/4 = 0.25

        var pack = new MapPack
        {
            SourceFormat = MapFormat.Kp,
            BinSize = (uint)bin.Length,
            Maps =
            [
                new MapEntry
                {
                    Index = 0,
                    Name = "RevFrac",
                    Shape = Shape.Curve,
                    Offset = 0x10,
                    Rows = 1,
                    Cols = 3,
                    Cell = CellType.U8,
                    X = new DataAxis(0x200, CellType.U16Lo, true, 3, new LinearScale(0.01, 0.0), "bar", 0, reverse: true),
                    Y = new IndexAxis(1),
                },
                new MapEntry
                {
                    Index = 1,
                    Name = "RecipFrac",
                    Shape = Shape.Curve,
                    Offset = 0x20,
                    Rows = 1,
                    Cols = 2,
                    Cell = CellType.U8,
                    X = new DataAxis(0x220, CellType.U16Lo, false, 2, LinearScale.Identity, "1/s", 0, reciprocal: true),
                    Y = new IndexAxis(1),
                },
            ],
        };

        WriteResult written = XdfCodec.Write(pack, new XdfWriteOptions
        {
            Title = "FracRevRecip",
            BinSize = (uint)bin.Length,
            VerifyBin = bin,
        });

        Assert.True(written.IsSuccess, written.Error);
        ReadResult readBack = XdfCodec.Read(written.Bytes!, bin.Length);
        Assert.True(readBack.IsSuccess, readBack.Error);

        LabelAxis revX = Assert.IsType<LabelAxis>(readBack.Pack!.Maps[0].X);
        Assert.Equal(["0.5", "0.25", "-0.1"], revX.Labels);

        LabelAxis recipX = Assert.IsType<LabelAxis>(readBack.Pack.Maps[1].X);
        Assert.Equal(["0.5", "0.25"], recipX.Labels);
    }

    [Fact]
    public void RoundTripsDisplayRadixThroughXdfOutputTypeAndDefaults()
    {
        var pack = new MapPack
        {
            SourceFormat = MapFormat.Kp,
            BinSize = 0x1000,
            Maps =
            [
                new MapEntry
                {
                    Index = 0,
                    Name = "HexScalar",
                    Shape = Shape.Scalar,
                    Offset = 0x10,
                    Rows = 1,
                    Cols = 1,
                    Cell = CellType.U8,
                    DisplayRadix = 16,
                },
                new MapEntry
                {
                    Index = 1,
                    Name = "HexTable",
                    Shape = Shape.Map,
                    Offset = 0x20,
                    Rows = 2,
                    Cols = 2,
                    Cell = CellType.U8,
                    DisplayRadix = 16,
                    X = new IndexAxis(2),
                    Y = new IndexAxis(2),
                },
            ],
        };

        WriteResult xdfOut = XdfCodec.Write(pack, new XdfWriteOptions { Title = "HexRT", BinSize = 0x1000 });
        Assert.True(xdfOut.IsSuccess, xdfOut.Error);

        ReadResult xdfRead = XdfCodec.Read(xdfOut.Bytes!, 0x1000);
        Assert.True(xdfRead.IsSuccess, xdfRead.Error);
        Assert.Equal(16, xdfRead.Pack!.Maps[0].DisplayRadix);
        Assert.Equal(16, xdfRead.Pack.Maps[1].DisplayRadix);

        // XDF -> KP292 conversion preserves hex display radix end-to-end
        ConversionResult conv = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.Xdf,
            InputBytes = xdfOut.Bytes!,
            InputName = "hex.xdf",
            OutputFormat = OutputFormat.Kp292,
        });
        Assert.True(conv.IsSuccess, conv.Error);
        ReadResult kpRead = KpCodec.Read(conv.OutputBytes!, 0x1000);
        Assert.True(kpRead.IsSuccess, kpRead.Error);
        Assert.Equal(16, kpRead.Pack!.Maps[0].DisplayRadix);
        Assert.Equal(16, kpRead.Pack.Maps[1].DisplayRadix);

        // <DEFAULTS outputtype="3" /> applies when an item omits <outputtype>
        string defaultHexXdf = """
            <XDFFORMAT version="1.80">
              <XDFHEADER>
                <DEFAULTS datasizeinbits="8" sigdigits="0" outputtype="3" signed="0" lsbfirst="1" float="0" />
                <REGION type="0xFFFFFFFF" startaddress="0x0" size="0x100" />
              </XDFHEADER>
              <XDFCONSTANT uniqueid="0x1">
                <title>DefaultHex</title>
                <EMBEDDEDDATA mmedtypeflags="0x00" mmedaddress="0x10" mmedelementsizebits="8" />
                <MATH equation="X"><VAR id="X" /></MATH>
              </XDFCONSTANT>
            </XDFFORMAT>
            """;
        ReadResult defRead = XdfCodec.Read(Encoding.UTF8.GetBytes(defaultHexXdf), 0x100);
        Assert.True(defRead.IsSuccess, defRead.Error);
        Assert.Equal(16, defRead.Pack!.Maps[0].DisplayRadix);
    }

    // Multi-ECU XDF features

    [Fact]
    public void SupportsSubtractAndPositiveBaseOffsetAndNonZeroRegionStart()
    {
        // Case A: ECU flash mapped at 0x800000 with subtract="1" and REGION startaddress="0x800000"
        string subtractXdf = """
            <XDFFORMAT version="1.80">
              <XDFHEADER>
                <BASEOFFSET offset="0x800000" subtract="1" />
                <DEFAULTS datasizeinbits="8" sigdigits="2" outputtype="1" signed="0" lsbfirst="0" float="0" />
                <REGION type="0xFFFFFFFF" startaddress="0x800000" size="0x10000" />
              </XDFHEADER>
              <XDFCONSTANT uniqueid="0x1">
                <title>GoodScalar</title>
                <EMBEDDEDDATA mmedtypeflags="0x10002" mmedaddress="0x801234" mmedelementsizebits="32" />
                <MATH equation="X"><VAR id="X" /></MATH>
              </XDFCONSTANT>
              <XDFCONSTANT uniqueid="0x2">
                <title>BeforeBase</title>
                <EMBEDDEDDATA mmedtypeflags="0x00" mmedaddress="0x7FFFF0" mmedelementsizebits="8" />
                <MATH equation="X"><VAR id="X" /></MATH>
              </XDFCONSTANT>
            </XDFFORMAT>
            """;

        ReadResult subRes = XdfCodec.Read(Encoding.UTF8.GetBytes(subtractXdf), binLength: 0x10000);
        Assert.True(subRes.IsSuccess, subRes.Error);
        Assert.Single(subRes.Pack!.Maps);
        Assert.Equal(0x1234, subRes.Pack.Maps[0].Offset);
        Assert.Equal(CellType.F32Lo, subRes.Pack.Maps[0].Cell);
        Assert.Single(subRes.Skipped);
        Assert.Equal("BeforeBase", subRes.Skipped[0].Name);

        // Case B: Positive BASEOFFSET (subtract="0")
        string addXdf = """
            <XDFFORMAT version="1.80">
              <XDFHEADER>
                <BASEOFFSET offset="0x1000" subtract="0" />
                <REGION type="0xFFFFFFFF" startaddress="0x0" size="0x4000" />
              </XDFHEADER>
              <XDFCONSTANT uniqueid="0x1">
                <title>ShiftedFloatHi</title>
                <EMBEDDEDDATA mmedtypeflags="0x10000" mmedaddress="0x200" mmedelementsizebits="32" />
                <MATH equation="X"><VAR id="X" /></MATH>
              </XDFCONSTANT>
            </XDFFORMAT>
            """;

        ReadResult addRes = XdfCodec.Read(Encoding.UTF8.GetBytes(addXdf), binLength: 0x4000);
        Assert.True(addRes.IsSuccess, addRes.Error);
        Assert.Single(addRes.Pack!.Maps);
        Assert.Equal(0x1200, addRes.Pack.Maps[0].Offset);
        Assert.Equal(CellType.F32Hi, addRes.Pack.Maps[0].Cell);

        // Case C: Non-zero REGION startaddress without BASEOFFSET
        string regionXdf = """
            <XDFFORMAT version="1.80">
              <XDFHEADER>
                <BASEOFFSET offset="0" subtract="0" />
                <REGION type="0xFFFFFFFF" startaddress="0x10000" size="0x20000" />
              </XDFHEADER>
              <XDFCONSTANT uniqueid="0x1">
                <title>InRegion</title>
                <EMBEDDEDDATA mmedtypeflags="0x02" mmedaddress="0x10500" mmedelementsizebits="16" />
                <MATH equation="X"><VAR id="X" /></MATH>
              </XDFCONSTANT>
              <XDFCONSTANT uniqueid="0x2">
                <title>PastRegion</title>
                <EMBEDDEDDATA mmedtypeflags="0x02" mmedaddress="0x30000" mmedelementsizebits="16" />
                <MATH equation="X"><VAR id="X" /></MATH>
              </XDFCONSTANT>
            </XDFFORMAT>
            """;

        ReadResult regRes = XdfCodec.Read(Encoding.UTF8.GetBytes(regionXdf));
        Assert.True(regRes.IsSuccess, regRes.Error);
        Assert.Equal(0x30000u, regRes.Pack!.BinSize);
        Assert.Single(regRes.Pack.Maps);
        Assert.Equal(0x10500, regRes.Pack.Maps[0].Offset);
        Assert.Single(regRes.Skipped);
        Assert.Equal("PastRegion", regRes.Skipped[0].Name);
    }

    // Formula parser edge cases

    [Theory]
    [InlineData("X", 1.0, 0.0)]
    [InlineData("0.5 * X + 12.5", 0.5, 12.5)]
    [InlineData("(X - 10) / 4", 0.25, -2.5)]
    [InlineData("-X * 1e-3", -0.001, 0.0)]
    [InlineData("((((X + 2) * 3) - 6) / 3)", 1.0, 0.0)]
    [InlineData("+(+X - (-5))", 1.0, 5.0)]
    [InlineData("X*0.0050000000-7.2200000000", 0.005, -7.22)]
    public void AcceptsValidLinearFormulas(string equation, double expectedFactor, double expectedOffset)
    {
        string xml = WrapSingleConstantFormula(equation);
        ReadResult res = XdfCodec.Read(Encoding.UTF8.GetBytes(xml));

        Assert.True(res.IsSuccess, res.Error);
        MapEntry map = Assert.Single(res.Pack!.Maps);
        Assert.Equal(expectedFactor, map.Scale.Factor, precision: 10);
        Assert.Equal(expectedOffset, map.Scale.Offset, precision: 10);
    }

    [Theory]
    [InlineData("X * X")]
    [InlineData("1 / X")]
    [InlineData("X / 0")]
    [InlineData("0 * X")]
    [InlineData("THIS()")]
    [InlineData("ABS(X)")]
    [InlineData("X ^ 2")]
    [InlineData("x * 2")]
    [InlineData("X +")]
    [InlineData("(X + 1")]
    [InlineData("X 2")]
    public void RejectsNonLinearOrInvalidFormulasCleanly(string equation)
    {
        string xml = WrapSingleConstantFormula(equation);
        ReadResult res = XdfCodec.Read(Encoding.UTF8.GetBytes(xml));

        Assert.True(res.IsSuccess, res.Error);
        Assert.Empty(res.Pack!.Maps);
        SkippedItem skipped = Assert.Single(res.Skipped);
        Assert.Equal("FormulaTest", skipped.Name);
        Assert.Contains("formula", skipped.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RejectsExcessiveFormulaNestingAndExtraVarAttributes()
    {
        string deep = new string('(', 40) + "X" + new string(')', 40);
        ReadResult deepRes = XdfCodec.Read(Encoding.UTF8.GetBytes(WrapSingleConstantFormula(deep)));
        Assert.True(deepRes.IsSuccess, deepRes.Error);
        Assert.Empty(deepRes.Pack!.Maps);
        Assert.Single(deepRes.Skipped);

        string multiVarXml = """
            <XDFFORMAT version="1.80">
              <XDFHEADER>
                <REGION type="0xFFFFFFFF" startaddress="0x0" size="0x100" />
              </XDFHEADER>
              <XDFCONSTANT uniqueid="0x1">
                <title>LinkedVar</title>
                <EMBEDDEDDATA mmedtypeflags="0x00" mmedaddress="0x10" mmedelementsizebits="8" />
                <MATH equation="X + 1"><VAR id="X" /><VAR id="Y" address="0x20" /></MATH>
              </XDFCONSTANT>
            </XDFFORMAT>
            """;

        ReadResult varRes = XdfCodec.Read(Encoding.UTF8.GetBytes(multiVarXml));
        Assert.True(varRes.IsSuccess, varRes.Error);
        Assert.Empty(varRes.Pack!.Maps);
        Assert.Single(varRes.Skipped);
    }

    // Encoding (CP-1252, UTF-8 BOM) & XML escaping

    [Fact]
    public void DecodesCp1252AndUtf8BomAndEscapesXmlSpecialChars()
    {
        // CP-1252 XDF with degree sign (0xB0) and German umlaut ü (0xFC)
        string cp1252Text = """
            <XDFFORMAT version="1.80">
              <XDFHEADER>
                <REGION type="0xFFFFFFFF" startaddress="0x0" size="0x100" />
              </XDFHEADER>
              <XDFCONSTANT uniqueid="0x1">
                <title>Zündung &amp; &lt;Temp&gt;</title>
                <description>Quoted "val" &apos;ok&apos;</description>
                <EMBEDDEDDATA mmedtypeflags="0x00" mmedaddress="0x10" mmedelementsizebits="8" />
                <units>°C</units>
                <MATH equation="X"><VAR id="X" /></MATH>
              </XDFCONSTANT>
            </XDFFORMAT>
            """;

        byte[] cp1252Bytes = Encoding.GetEncoding(1252).GetBytes(cp1252Text);
        ReadResult cpRes = XdfCodec.Read(cp1252Bytes);
        Assert.True(cpRes.IsSuccess, cpRes.Error);
        MapEntry cpMap = Assert.Single(cpRes.Pack!.Maps);
        Assert.Equal("Zündung & <Temp>", cpMap.Name);
        Assert.Equal("Quoted \"val\" 'ok'", cpMap.Description);
        Assert.Equal("°C", cpMap.Unit);

        // Round-trip through XdfCodec.Write with non-XML characters U+FFFE/U+FFFF sanitized
        var withNonChars = cpRes.Pack with
        {
            Maps = [cpMap with { Description = "Line1\nLine2 \uFFFE\uFFFF" }],
        };

        WriteResult written = XdfCodec.Write(withNonChars);
        Assert.True(written.IsSuccess, written.Error);

        // Prepend UTF-8 BOM and read back
        byte[] bomBytes = [0xEF, 0xBB, 0xBF, .. written.Bytes!];
        ReadResult bomRes = XdfCodec.Read(bomBytes);
        Assert.True(bomRes.IsSuccess, bomRes.Error);
        MapEntry bomMap = Assert.Single(bomRes.Pack!.Maps);
        Assert.Equal("Zündung & <Temp>", bomMap.Name);
        Assert.Equal("°C", bomMap.Unit);
        Assert.Equal("Line1\nLine2 \uFFFD\uFFFD", bomMap.Description);
    }

    // Error & malformed-input cases

    [Fact]
    public void FailsClosedOnMalformedXmlDtdNonXdfAndBinSizeMismatch()
    {
        Assert.False(XdfCodec.Read(ReadOnlySpan<byte>.Empty).IsSuccess);
        Assert.False(XdfCodec.Read("<XDFFORMAT><unclosed>"u8).IsSuccess);
        Assert.False(XdfCodec.Read("<NOTXDF />"u8).IsSuccess);

        // DTD must be prohibited
        byte[] dtd = "<!DOCTYPE x [<!ENTITY a \"b\">]><XDFFORMAT />"u8.ToArray();
        Assert.False(XdfCodec.Read(dtd).IsSuccess);

        // BIN size mismatch
        string xdf = """
            <XDFFORMAT version="1.80">
              <XDFHEADER>
                <REGION type="0xFFFFFFFF" startaddress="0x0" size="0x1000" />
              </XDFHEADER>
            </XDFFORMAT>
            """;
        ReadResult mismatch = XdfCodec.Read(Encoding.UTF8.GetBytes(xdf), binLength: 0x2000);
        Assert.False(mismatch.IsSuccess);
        Assert.Contains("4096", mismatch.Error!);
    }

    [Fact]
    public void SkipsUnsupportedStridesBitfieldsLinkedAxesOutOfBoundsAndCountsNonMapItems()
    {
        string xdf = """
            <XDFFORMAT version="1.80">
              <XDFHEADER>
                <REGION type="0xFFFFFFFF" startaddress="0x0" size="0x100" />
              </XDFHEADER>
              <XDFCONSTANT uniqueid="0x1">
                <title>PastEnd</title>
                <EMBEDDEDDATA mmedtypeflags="0x00" mmedaddress="0xFF" mmedelementsizebits="16" />
                <MATH equation="X"><VAR id="X" /></MATH>
              </XDFCONSTANT>
              <XDFCONSTANT uniqueid="0x2">
                <title>NonZeroStride</title>
                <EMBEDDEDDATA mmedtypeflags="0x00" mmedaddress="0x10" mmedelementsizebits="16" mmedmajorstridebits="32" />
                <MATH equation="X"><VAR id="X" /></MATH>
              </XDFCONSTANT>
              <XDFCONSTANT uniqueid="0x3">
                <title>ContiguousMajorStrideOk</title>
                <EMBEDDEDDATA mmedtypeflags="0x02" mmedaddress="0x20" mmedelementsizebits="16" mmedmajorstridebits="16" />
                <MATH equation="X"><VAR id="X" /></MATH>
              </XDFCONSTANT>
              <XDFCONSTANT uniqueid="0x4">
                <title>OctalAddress</title>
                <EMBEDDEDDATA mmedtypeflags="0x00" mmedaddress="010" mmedelementsizebits="8" />
                <MATH equation="X"><VAR id="X" /></MATH>
              </XDFCONSTANT>
              <XDFTABLE uniqueid="0x5">
                <title>LinkedAxisTable</title>
                <XDFAXIS id="x">
                  <indexcount>2</indexcount>
                  <embedinfo type="3" linkobjid="0x99" />
                </XDFAXIS>
                <XDFAXIS id="y">
                  <indexcount>1</indexcount>
                </XDFAXIS>
                <XDFAXIS id="z">
                  <EMBEDDEDDATA mmedtypeflags="0x00" mmedaddress="0x30" mmedelementsizebits="8" mmedrowcount="1" mmedcolcount="2" />
                  <MATH equation="X"><VAR id="X" /></MATH>
                </XDFAXIS>
              </XDFTABLE>
              <XDFFLAG uniqueid="0x6"><title>Flag1</title></XDFFLAG>
              <XDFPATCH uniqueid="0x7"><title>Patch1</title></XDFPATCH>
              <XDFCHECKSUM uniqueid="0x8"><title>Checksum1</title></XDFCHECKSUM>
            </XDFFORMAT>
            """;

        ReadResult res = XdfCodec.Read(Encoding.UTF8.GetBytes(xdf), binLength: 0x100);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(5, res.Pack!.TotalItemsSeen);

        MapEntry ok = Assert.Single(res.Pack.Maps);
        Assert.Equal("ContiguousMajorStrideOk", ok.Name);

        Assert.Equal(4, res.Skipped.Count);
        Assert.Contains(res.Skipped, s => s.Name == "PastEnd" && s.Reason.Contains("outside", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(res.Skipped, s => s.Name == "NonZeroStride" && s.Reason.Contains("mmedmajorstridebits", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(res.Skipped, s => s.Name == "OctalAddress");
        Assert.Contains(res.Skipped, s => s.Name == "LinkedAxisTable" && s.Reason.Contains("another item", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(1, res.Pack.OtherItems["XDFFLAG"]);
        Assert.Equal(1, res.Pack.OtherItems["XDFPATCH"]);
        Assert.Equal(1, res.Pack.OtherItems["XDFCHECKSUM"]);
        Assert.Contains(res.Notes, n => n.Contains("non-map", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void WriteEnforcesMaxBytesLimit()
    {
        var pack = new MapPack
        {
            SourceFormat = MapFormat.Xdf,
            BinSize = 0x1000,
            Maps =
            [
                new MapEntry { Index = 0, Name = "V0", Shape = Shape.Scalar, Offset = 0, Cell = CellType.U8 },
                new MapEntry { Index = 1, Name = "V1", Shape = Shape.Scalar, Offset = 1, Cell = CellType.U8 },
            ],
        };

        WriteResult full = XdfCodec.Write(pack, new XdfWriteOptions { Title = "T", Description = "D", BinSize = 0x1000 });
        Assert.True(full.IsSuccess, full.Error);

        WriteResult exact = XdfCodec.Write(pack, new XdfWriteOptions { Title = "T", Description = "D", BinSize = 0x1000, MaxBytes = full.Bytes!.Length });
        Assert.True(exact.IsSuccess, exact.Error);

        WriteResult oneTooSmall = XdfCodec.Write(pack, new XdfWriteOptions { Title = "T", Description = "D", BinSize = 0x1000, MaxBytes = full.Bytes.Length - 1 });
        Assert.False(oneTooSmall.IsSuccess);
    }

    [Fact]
    public void RejectsDeeplyNestedXmlWithoutStackOverflow()
    {
        const int depth = 100;
        var sb = new StringBuilder();
        sb.Append("<XDFFORMAT version=\"1.80\"><XDFHEADER><REGION startaddress=\"0x0\" size=\"0x100\" /></XDFHEADER>");
        sb.Append("<XDFCONSTANT uniqueid=\"0x1\"><title>");
        for (int i = 0; i < depth; i++) sb.Append("<a>");
        sb.Append('x');
        for (int i = 0; i < depth; i++) sb.Append("</a>");
        sb.Append("</title><EMBEDDEDDATA mmedtypeflags=\"0x00\" mmedaddress=\"0x10\" mmedelementsizebits=\"8\" /></XDFCONSTANT></XDFFORMAT>");

        ReadResult res = XdfCodec.Read(Encoding.UTF8.GetBytes(sb.ToString()));
        Assert.False(res.IsSuccess);
        Assert.Contains("depth", res.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RegionSizeZeroIsTreatedAsUnspecifiedAndWriterOmitsOrInfersSize()
    {
        string sizeZeroXdf = """
            <XDFFORMAT version="1.80">
              <XDFHEADER>
                <REGION type="0xFFFFFFFF" startaddress="0x0" size="0x0" />
              </XDFHEADER>
              <XDFCONSTANT uniqueid="0x1">
                <title>BoostTarget</title>
                <EMBEDDEDDATA mmedtypeflags="0x02" mmedaddress="0x100" mmedelementsizebits="16" />
                <MATH equation="0.1 * X"><VAR id="X" /></MATH>
              </XDFCONSTANT>
            </XDFFORMAT>
            """;

        ReadResult readNoBin = XdfCodec.Read(Encoding.UTF8.GetBytes(sizeZeroXdf));
        Assert.True(readNoBin.IsSuccess, readNoBin.Error);
        Assert.Null(readNoBin.Pack!.BinSize);
        Assert.Single(readNoBin.Pack.Maps);
        Assert.Empty(readNoBin.Skipped);

        ReadResult readWithBin = XdfCodec.Read(Encoding.UTF8.GetBytes(sizeZeroXdf), binLength: 0x1000);
        Assert.True(readWithBin.IsSuccess, readWithBin.Error);
        Assert.Equal(0x1000u, readWithBin.Pack!.BinSize);
        Assert.Single(readWithBin.Pack.Maps);

        // Writer omits size when BinSize is unknown and VerifyBin is absent
        WriteResult writtenNoSize = XdfCodec.Write(readNoBin.Pack);
        Assert.True(writtenNoSize.IsSuccess, writtenNoSize.Error);
        string noSizeXml = Encoding.UTF8.GetString(writtenNoSize.Bytes!);
        Assert.DoesNotContain("size=\"0x0\"", noSizeXml);
        Assert.DoesNotContain(" size=\"", noSizeXml);

        ReadResult roundTripNoSize = XdfCodec.Read(writtenNoSize.Bytes!);
        Assert.True(roundTripNoSize.IsSuccess, roundTripNoSize.Error);
        Assert.Null(roundTripNoSize.Pack!.BinSize);
        Assert.Single(roundTripNoSize.Pack.Maps);

        // Writer infers size from VerifyBin when BinSize is null or 0
        byte[] bin = new byte[0x1000];
        WriteResult writtenFromVerify = XdfCodec.Write(readNoBin.Pack, new XdfWriteOptions { BinSize = 0, VerifyBin = bin });
        Assert.True(writtenFromVerify.IsSuccess, writtenFromVerify.Error);
        string verifyXml = Encoding.UTF8.GetString(writtenFromVerify.Bytes!);
        Assert.Contains("size=\"0x1000\"", verifyXml);

        // Converter XDF -> KP292 prompts for BIN, then succeeds once supplied
        ConversionResult needsBin = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.Xdf,
            InputBytes = Encoding.UTF8.GetBytes(sizeZeroXdf),
            InputName = "nosize.xdf",
            OutputFormat = OutputFormat.Kp292,
        });
        Assert.False(needsBin.IsSuccess);
        Assert.True(needsBin.NeedsBin);

        ConversionResult withBin = Converter.Convert(new ConversionRequest
        {
            InputFormat = MapFormat.Xdf,
            InputBytes = Encoding.UTF8.GetBytes(sizeZeroXdf),
            InputName = "nosize.xdf",
            BinBytes = bin,
            OutputFormat = OutputFormat.Kp292,
        });
        Assert.True(withBin.IsSuccess, withBin.Error);
    }

    [Fact]
    public void WriteWithoutVerifyBinFallsBackForReversedAndReciprocalDataAxes()
    {
        var pack = new MapPack
        {
            SourceFormat = MapFormat.A2l,
            BinSize = 0x200,
            Maps =
            [
                new MapEntry
                {
                    Index = 0,
                    Name = "ReversedCurve",
                    Shape = Shape.Curve,
                    Offset = 0x20,
                    Rows = 1,
                    Cols = 3,
                    Cell = CellType.U8,
                    X = new DataAxis(0x100, CellType.U16Lo, false, 3, new LinearScale(10.0, 0.0), "rpm", 0, reverse: true),
                    Y = new IndexAxis(1),
                },
                new MapEntry
                {
                    Index = 1,
                    Name = "ReciprocalCurve",
                    Shape = Shape.Curve,
                    Offset = 0x30,
                    Rows = 1,
                    Cols = 3,
                    Cell = CellType.U8,
                    X = new DataAxis(0x100, CellType.U16Lo, false, 3, new LinearScale(0.001, 0.0), "1/s", 2, reciprocal: true),
                    Y = new IndexAxis(1),
                },
            ],
        };

        WriteResult written = XdfCodec.Write(pack, new XdfWriteOptions { BinSize = 0x200 });
        Assert.True(written.IsSuccess, written.Error);
        Assert.Equal(2, written.Notes.Count);
        Assert.Contains(written.Notes, n => n.Contains("reversed", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(written.Notes, n => n.Contains("reciprocal", StringComparison.OrdinalIgnoreCase));

        ReadResult readBack = XdfCodec.Read(written.Bytes!, binLength: 0x200);
        Assert.True(readBack.IsSuccess, readBack.Error);
        Assert.Equal(3, Assert.IsType<IndexAxis>(readBack.Pack!.Maps[0].X).Count);
        Assert.Equal(3, Assert.IsType<IndexAxis>(readBack.Pack.Maps[1].X).Count);
    }

    [Fact]
    public void WriteHandlesNonPositiveDataAxisCountWithoutOverflow()
    {
        byte[] bin = new byte[0x200];
        var pack = new MapPack
        {
            SourceFormat = MapFormat.Xdf,
            BinSize = (uint)bin.Length,
            Maps =
            [
                new MapEntry
                {
                    Index = 0,
                    Name = "NegativeCountAxis",
                    Shape = Shape.Curve,
                    Offset = 0x20,
                    Rows = 1,
                    Cols = 3,
                    Cell = CellType.U8,
                    X = new DataAxis(0x100, CellType.U16Lo, false, count: -1, LinearScale.Identity),
                    Y = new IndexAxis(1),
                },
                new MapEntry
                {
                    Index = 1,
                    Name = "ZeroCountAxis",
                    Shape = Shape.Curve,
                    Offset = 0x30,
                    Rows = 1,
                    Cols = 2,
                    Cell = CellType.U8,
                    X = new DataAxis(0x110, CellType.U16Lo, false, count: 0, LinearScale.Identity),
                    Y = new IndexAxis(1),
                },
            ],
        };

        WriteResult withBin = XdfCodec.Write(pack, new XdfWriteOptions { BinSize = (uint)bin.Length, VerifyBin = bin });
        Assert.True(withBin.IsSuccess, withBin.Error);
        Assert.Equal(2, withBin.Notes.Count);

        ReadResult readBack = XdfCodec.Read(withBin.Bytes!, bin.Length);
        Assert.True(readBack.IsSuccess, readBack.Error);
        Assert.Equal(3, Assert.IsType<IndexAxis>(readBack.Pack!.Maps[0].X).Count);
        Assert.Equal(2, Assert.IsType<IndexAxis>(readBack.Pack.Maps[1].X).Count);
    }

    [Fact]
    public void WriteEscapesCrlfWithoutSpuriousSpaceAndPreservesBareCrAsSpace()
    {
        var pack = new MapPack
        {
            SourceFormat = MapFormat.A2l,
            BinSize = 0x100,
            Maps =
            [
                new MapEntry
                {
                    Index = 0,
                    Name = "CrlfMap",
                    Description = "Line1\r\nLine2\r\nLine3\rTail\r",
                    Shape = Shape.Scalar,
                    Offset = 0x10,
                    Cell = CellType.U8,
                },
            ],
        };

        WriteResult written = XdfCodec.Write(pack, new XdfWriteOptions { BinSize = 0x100 });
        Assert.True(written.IsSuccess, written.Error);

        string xml = Encoding.UTF8.GetString(written.Bytes!);
        Assert.Contains("<description>Line1&#10;Line2&#10;Line3 Tail </description>", xml);

        ReadResult readBack = XdfCodec.Read(written.Bytes!, 0x100);
        Assert.True(readBack.IsSuccess, readBack.Error);
        Assert.Equal("Line1\nLine2\nLine3 Tail ", readBack.Pack!.Maps[0].Description);
    }

    // Optional local real-XDF checks (set MAPPACK_FIXTURES_DIR to run)

    [Fact]
    public void OptionalLocalRealXdfParityCheck()
    {
        string? fixturesDir = Environment.GetEnvironmentVariable("MAPPACK_FIXTURES_DIR");
        if (string.IsNullOrWhiteSpace(fixturesDir) || !Directory.Exists(fixturesDir))
            return;

        var enumOpts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MatchCasing = MatchCasing.CaseInsensitive,
        };

        foreach (string path in Directory.EnumerateFiles(fixturesDir, "*.xdf", enumOpts))
        {
            byte[] raw = File.ReadAllBytes(path);
            ReadResult read = XdfCodec.Read(raw);
            Assert.True(read.IsSuccess, $"Failed reading {path}: {read.Error}");
            Assert.NotNull(read.Pack);
            Assert.NotEmpty(read.Pack!.Maps);

            WriteResult written = XdfCodec.Write(read.Pack, new XdfWriteOptions
            {
                Title = Path.GetFileNameWithoutExtension(path),
                Description = "Parity round-trip",
                BinSize = read.Pack.BinSize,
            });
            Assert.True(written.IsSuccess, $"Failed writing {path}: {written.Error}");

            ReadResult roundTrip = XdfCodec.Read(written.Bytes!, read.Pack.BinSize is { } bs ? (int)bs : null);
            Assert.True(roundTrip.IsSuccess, $"Failed re-reading {path}: {roundTrip.Error}");
            Assert.Empty(roundTrip.Skipped);
            Assert.Equal(read.Pack.Maps.Count - written.Skipped.Count, roundTrip.Pack!.Maps.Count);
        }
    }

    private static string WrapSingleConstantFormula(string equation) => $"""
        <XDFFORMAT version="1.80">
          <XDFHEADER>
            <REGION type="0xFFFFFFFF" startaddress="0x0" size="0x100" />
          </XDFHEADER>
          <XDFCONSTANT uniqueid="0x1">
            <title>FormulaTest</title>
            <EMBEDDEDDATA mmedtypeflags="0x00" mmedaddress="0x10" mmedelementsizebits="8" />
            <MATH equation="{equation}"><VAR id="X" /></MATH>
          </XDFCONSTANT>
        </XDFFORMAT>
        """;
}
