using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using MapPackCore;

namespace MapPackCore.Tests;

public class A2lReaderTests
{
    static A2lReaderTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    // Little-endian (MSB_LAST): VALUE, VAL_BLK, CURVE, MAP (ROW_DIR & COLUMN_DIR), axes, conversions, folders, EPK

    [Fact]
    public void ReadsLittleEndianA2lWithAllObjectTypesAxesConversionsFoldersAndStrictEpk()
    {
        // Flash: 0x80000000..0x80000200 (0x100 CODE + 0x100 DATA calibration)
        const uint romBase = 0x8000_0000;
        byte[] bin = new byte[0x200];

        // EPK at 0x80000010 (offset 0x10)
        Encoding.Latin1.GetBytes("TEST/EPK/1").CopyTo(bin, 0x10);

        // 0x80000100 (0x100): VAL_LIN (UWORD, 200 -> 200 * 0.5 - 10 = 90.0 Nm)
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x100, 2), 200);

        // 0x80000104 (0x104): BLK_U8 (VAL_BLK, 4 UBYTEs: 1, 2, 3, 4)
        bin[0x104] = 1;
        bin[0x105] = 2;
        bin[0x106] = 3;
        bin[0x107] = 4;

        // 0x80000110 (0x110): CRV_STD (CURVE, UBYTE count=4, 4 UBYTE X pts [10,20,30,40], 4 UBYTE vals [5,6,7,8])
        bin[0x110] = 4;
        bin[0x111] = 10;
        bin[0x112] = 20;
        bin[0x113] = 30;
        bin[0x114] = 40;
        bin[0x115] = 5;
        bin[0x116] = 6;
        bin[0x117] = 7;
        bin[0x118] = 8;

        // 0x80000120 (0x120): MAP_COL (MAP, COLUMN_DIR, UWORD nx=3, UWORD ny=2, 3 UWORD X, 2 UWORD Y, 6 SWORD vals)
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x120, 2), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x122, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x124, 2), 100);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x126, 2), 200);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x128, 2), 300);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x12A, 2), 10);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x12C, 2), 20);
        for (int i = 0; i < 6; i++)
            BinaryPrimitives.WriteInt16LittleEndian(bin.AsSpan(0x12E + i * 2, 2), (short)((i - 2) * 10));

        // 0x80000140 (0x140): MAP_ROW (MAP, ROW_DIR, COM_AXIS X + FIX_AXIS_PAR Y, 2x3 = 6 UBYTE vals)
        for (int i = 0; i < 6; i++)
            bin[0x140 + i] = (byte)(i + 1);

        // 0x80000150 (0x150): AX_SHARED (AXIS_PTS: UBYTE count=3 at 0x150, align UWORD -> 0x152, 3 UWORD pts [500,1000,1500])
        bin[0x150] = 3;
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x152, 2), 500);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x154, 2), 1000);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x156, 2), 1500);

        // 0x80000160 (0x160): CRV_FIXDIST (FIX_AXIS_PAR_DIST 0 100 4, 4 UBYTE vals)
        bin[0x160] = 11;
        bin[0x161] = 22;
        bin[0x162] = 33;
        bin[0x163] = 44;

        // 0x80000168 (0x168): CRV_FIXLIST (FIX_AXIS_PAR_LIST [15, 30, 60], 3 UBYTE vals)
        bin[0x168] = 1;
        bin[0x169] = 2;
        bin[0x16A] = 3;

        // 0x80000170 (0x170): VAL_CURVED (curved RAT_FUNC -> raw-shown with note)
        bin[0x170] = 50;

        // 0x80000172 (0x172): VAL_VERB (TAB_VERB -> raw-shown with note & raw limits)
        bin[0x172] = 1;

        // 0x80000174 (0x174): VAL_TAB (TAB_INTP -> raw-shown with note)
        bin[0x174] = 128;

        // 0x80000180 (0x180): MAP_ONEROW (MAP with 1 stored BIN row -> stays Shape.Map!)
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x180, 2), 2); // nx=2
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x182, 2), 1); // ny=1
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x184, 2), 10);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x186, 2), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x188, 2), 99);
        BinaryPrimitives.WriteInt16LittleEndian(bin.AsSpan(0x18A, 2), 42);
        BinaryPrimitives.WriteInt16LittleEndian(bin.AsSpan(0x18C, 2), 84);

        // 0x800001A0 (0x1A0): CRV_NONLIN_AXIS (STD_AXIS with TAB_VERB conversion -> falls back to LabelAxis)
        bin[0x1A0] = 2;
        bin[0x1A1] = 0;
        bin[0x1A2] = 1;
        bin[0x1A3] = 77;
        bin[0x1A4] = 88;

        // 0x800001B0 (0x1B0): VAL_BITFIELD (partial BIT_MASK 0x0F -> skipped)
        bin[0x1B0] = 0x05;

        // 0x800001B2 (0x1B2): VAL_ASCII (ASCII -> skipped)
        Encoding.ASCII.GetBytes("ID01").CopyTo(bin, 0x1B2);

        const string a2lText = """
            ASAP2_VERSION 1 61
            /begin PROJECT Demo "LE test"
              /begin MODULE ECU ""
                /begin MOD_COMMON ""
                  BYTE_ORDER MSB_LAST
                  ALIGNMENT_BYTE 1
                  ALIGNMENT_WORD 2
                  ALIGNMENT_LONG 4
                /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "TEST/EPK/1"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR

                /begin RECORD_LAYOUT RL_Uw FNC_VALUES 1 UWORD ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_CrvStd
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X 2 UBYTE INDEX_INCR DIRECT
                  FNC_VALUES 3 UBYTE ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_MapCol
                  NO_AXIS_PTS_X 1 UWORD
                  NO_AXIS_PTS_Y 2 UWORD
                  AXIS_PTS_X 3 UWORD INDEX_INCR DIRECT
                  AXIS_PTS_Y 4 UWORD INDEX_INCR DIRECT
                  FNC_VALUES 5 SWORD COLUMN_DIR DIRECT
                /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_AxShared
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X 2 UWORD INDEX_INCR DIRECT
                /end RECORD_LAYOUT

                /begin COMPU_METHOD cm_id "" IDENTICAL "%6.0" "-" /end COMPU_METHOD
                /begin COMPU_METHOD cm_lin "" LINEAR "%6.2" "Nm" COEFFS_LINEAR 0.5 -10.0 /end COMPU_METHOD
                /begin COMPU_METHOD cm_rat_lin "" RAT_FUNC "%6.3" "%" COEFFS 0 128 0 0 0 3 /end COMPU_METHOD
                /begin COMPU_METHOD cm_rat_curve "" RAT_FUNC "%6.2" "ms" COEFFS 0 1 0 0 0.01 1 /end COMPU_METHOD
                /begin COMPU_METHOD cm_verb "" TAB_VERB "%4.0" "" COMPU_TAB_REF vtab_onoff /end COMPU_METHOD
                /begin COMPU_METHOD cm_tab "" TAB_INTP "%6.1" "deg" COMPU_TAB_REF tab_interp /end COMPU_METHOD
                /begin COMPU_VTAB vtab_onoff "" TAB_VERB 2 0 "OFF" 1 "ON" /end COMPU_VTAB
                /begin COMPU_TAB tab_interp "" TAB_INTP 2 0 10.0 255 90.0 /end COMPU_TAB

                /begin AXIS_PTS AX_SHARED "Shared RPM" 0x80000150 rpm RL_AxShared 0 cm_id 8 0 8000 /end AXIS_PTS

                /begin CHARACTERISTIC VAL_LIN "Linear torque" VALUE 0x80000100 RL_Uw 0 cm_lin -10 1000
                  READ_ONLY
                /end CHARACTERISTIC
                /begin CHARACTERISTIC BLK_U8 "Byte block" VAL_BLK 0x80000104 RL_Ub 0 cm_id 0 255
                  NUMBER 4
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_STD "Std curve" CURVE 0x80000110 RL_CrvStd 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS x_in cm_id 8 0 255 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC MAP_COL "Col-major map" MAP 0x80000120 RL_MapCol 0 cm_rat_lin -100 100
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 8 0 8000 /end AXIS_DESCR
                  /begin AXIS_DESCR STD_AXIS load cm_id 8 0 100 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC MAP_ROW "Row-major map" MAP 0x80000140 RL_Ub 0 cm_id 0 255
                  /begin AXIS_DESCR COM_AXIS rpm cm_id 8 0 8000 AXIS_PTS_REF AX_SHARED /end AXIS_DESCR
                  /begin AXIS_DESCR FIX_AXIS gear cm_id 2 0 10 FIX_AXIS_PAR 1 1 2 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_FIXDIST "Fix dist" CURVE 0x80000160 RL_Ub 0 cm_id 0 255
                  /begin AXIS_DESCR FIX_AXIS n cm_id 4 0 500 FIX_AXIS_PAR_DIST 0 100 4 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_FIXLIST "Fix list" CURVE 0x80000168 RL_Ub 0 cm_id 0 255
                  /begin AXIS_DESCR FIX_AXIS n cm_id 3 0 100 /begin FIX_AXIS_PAR_LIST 15 30 60 /end FIX_AXIS_PAR_LIST /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC VAL_CURVED "Curved formula" VALUE 0x80000170 RL_Ub 0 cm_rat_curve 0 100 /end CHARACTERISTIC
                /begin CHARACTERISTIC VAL_VERB "Verbal switch" VALUE 0x80000172 RL_Ub 0 cm_verb 0 1 /end CHARACTERISTIC
                /begin CHARACTERISTIC VAL_TAB "Table conv" VALUE 0x80000174 RL_Ub 0 cm_tab 0 100 /end CHARACTERISTIC
                /begin CHARACTERISTIC MAP_ONEROW "One-row map" MAP 0x80000180 RL_MapCol 0 cm_id -1000 1000
                  /begin AXIS_DESCR STD_AXIS x cm_id 4 0 100 /end AXIS_DESCR
                  /begin AXIS_DESCR STD_AXIS y cm_id 1 0 100 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_NONLIN_AXIS "Verbal axis" CURVE 0x800001A0 RL_CrvStd 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS mode cm_verb 4 0 1 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC VAL_BITFIELD "Bitfield" VALUE 0x800001B0 RL_Ub 0 cm_id 0 15
                  BIT_MASK 0x0F
                /end CHARACTERISTIC
                /begin CHARACTERISTIC VAL_ASCII "Id text" ASCII 0x800001B2 RL_Ub 0 cm_id 0 255
                  NUMBER 4
                /end CHARACTERISTIC
                /begin CHARACTERISTIC VAL_CUBOID "3D" CUBOID 0x800001B8 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC

                /begin FUNCTION Root "Top"
                  /begin SUB_FUNCTION SubTorque CycleA /end SUB_FUNCTION
                /end FUNCTION
                /begin FUNCTION SubTorque "Torque"
                  /begin DEF_CHARACTERISTIC VAL_LIN MAP_COL /end DEF_CHARACTERISTIC
                /end FUNCTION
                /begin FUNCTION CycleA ""
                  /begin SUB_FUNCTION CycleB /end SUB_FUNCTION
                /end FUNCTION
                /begin FUNCTION CycleB ""
                  /begin SUB_FUNCTION CycleA /end SUB_FUNCTION
                  /begin DEF_CHARACTERISTIC CRV_STD /end DEF_CHARACTERISTIC
                /end FUNCTION
                /begin GROUP GrpMisc "Misc" ROOT
                  /begin REF_CHARACTERISTIC BLK_U8 /end REF_CHARACTERISTIC
                /end GROUP
              /end MODULE
            /end PROJECT
            """;

        byte[] a2lBytes = Encoding.UTF8.GetBytes(a2lText);
        A2lReadResult result = A2lReader.Read(a2lBytes, bin);
        Assert.True(result.IsSuccess, result.Error);

        A2lLayoutInfo layout = result.Layout!;
        Assert.Equal(romBase, layout.RomBase);
        Assert.Equal(0x8000_0200ul, layout.RomEnd);
        Assert.Single(layout.CalibrationSegments);
        Assert.Equal((0x8000_0100u, 0x8000_0200ul), layout.CalibrationSegments[0]);
        Assert.Equal(0x8000_0010u, layout.EpkAddress);
        Assert.Equal("TEST/EPK/1", layout.Epk);
        Assert.False(layout.IsBigEndian);

        MapPack pack = result.Pack!;
        Assert.Equal(MapFormat.A2l, pack.SourceFormat);
        Assert.Equal(15, pack.TotalItemsSeen);
        Assert.Equal(12, pack.Maps.Count);
        Assert.Equal(3, pack.Skipped.Count); // BIT_MASK, ASCII, CUBOID
        Assert.Equal(1, result.AsciiSkippedCount);
        Assert.Equal(3, result.RawShownCount); // VAL_CURVED, VAL_VERB, VAL_TAB

        // Axis breakdown:
        // Inline STD_AXIS: CRV_STD.X (1) + MAP_COL.X,Y (2) + MAP_ONEROW.X,Y (2) = 5
        // Shared COM_AXIS: MAP_ROW.X (1) = 1
        // Label axes: MAP_ROW.Y (FIX_PAR), CRV_FIXDIST.X (FIX_DIST), CRV_FIXLIST.X (FIX_LIST), CRV_NONLIN_AXIS.X (TAB_VERB) = 4
        // Index axes: BLK_U8.X,Y (2) + CRV_STD.Y (1) + CRV_FIXDIST.Y (1) + CRV_FIXLIST.Y (1) + CRV_NONLIN_AXIS.Y (1) = 6
        Assert.Equal(5, result.InlineAxes);
        Assert.Equal(1, result.SharedAxes);
        Assert.Equal(4, result.LabelAxes);
        Assert.Equal(6, result.IndexAxes);

        MapEntry ByName(string n) => pack.Maps.Single(m => m.Name == n);

        // VALUE + linear scale + READ_ONLY note + folder
        MapEntry valLin = ByName("VAL_LIN");
        Assert.Equal(Shape.Scalar, valLin.Shape);
        Assert.Equal("Root/SubTorque", valLin.Folder);
        Assert.Equal("Linear torque", valLin.Description);
        Assert.Equal(0x100, valLin.Offset);
        Assert.Equal(CellType.U16Lo, valLin.Cell);
        Assert.Equal(new LinearScale(0.5, -10.0), valLin.Scale);
        Assert.Equal([90.0], valLin.TryReadPhysicalValues(bin));
        Assert.Contains(valLin.Notes, n => n.Message.Contains("READ_ONLY"));

        // VAL_BLK + GROUP folder
        MapEntry blk = ByName("BLK_U8");
        Assert.Equal(Shape.Curve, blk.Shape);
        Assert.Equal("GrpMisc", blk.Folder);
        Assert.Equal(4, blk.Cols);
        Assert.Equal([1.0, 2.0, 3.0, 4.0], blk.TryReadPhysicalValues(bin));

        // CURVE + STD_AXIS + cycle-safe folder
        MapEntry crv = ByName("CRV_STD");
        Assert.Equal(Shape.Curve, crv.Shape);
        Assert.Equal("Root/CycleA/CycleB", crv.Folder);
        DataAxis crvX = Assert.IsType<DataAxis>(crv.X);
        Assert.Equal(0x111, crvX.Offset);
        Assert.False(crvX.IsShared);
        Assert.Equal(4, crvX.Count);
        Assert.Equal(0x115, crv.Offset);

        // MAP COLUMN_DIR + RAT_FUNC linear
        MapEntry mapCol = ByName("MAP_COL");
        Assert.Equal(Shape.Map, mapCol.Shape);
        Assert.True(mapCol.ColumnMajor);
        Assert.Equal(2, mapCol.Rows);
        Assert.Equal(3, mapCol.Cols);
        Assert.Equal(0x12E, mapCol.Offset);
        Assert.Equal(CellType.U16Lo, mapCol.Cell);
        Assert.True(mapCol.Signed);
        Assert.Equal(3.0 / 128.0, mapCol.Scale.Factor, precision: 12);
        DataAxis mapColX = Assert.IsType<DataAxis>(mapCol.X);
        DataAxis mapColY = Assert.IsType<DataAxis>(mapCol.Y);
        Assert.Equal(0x124, mapColX.Offset);
        Assert.Equal(0x12A, mapColY.Offset);

        // MAP ROW_DIR + COM_AXIS + FIX_AXIS_PAR
        MapEntry mapRow = ByName("MAP_ROW");
        Assert.Equal(Shape.Map, mapRow.Shape);
        Assert.False(mapRow.ColumnMajor);
        DataAxis sharedX = Assert.IsType<DataAxis>(mapRow.X);
        Assert.True(sharedX.IsShared);
        Assert.Equal(0x152, sharedX.Offset); // UBYTE count at 0x150 aligned to UWORD at 0x152
        Assert.Equal(3, sharedX.Count);
        LabelAxis fixParY = Assert.IsType<LabelAxis>(mapRow.Y);
        Assert.Equal(["1", "3"], fixParY.Labels); // offset 1, shift 1 => step 2 => [1, 3]
        Assert.Equal([1.0, 3.0], fixParY.NumericValues);

        // FIX_AXIS_PAR_DIST & FIX_AXIS_PAR_LIST carry numeric values for KP free-editable axes
        LabelAxis fixDistX = Assert.IsType<LabelAxis>(ByName("CRV_FIXDIST").X);
        Assert.Equal(["0", "100", "200", "300"], fixDistX.Labels);
        Assert.Equal([0.0, 100.0, 200.0, 300.0], fixDistX.NumericValues);

        LabelAxis fixListX = Assert.IsType<LabelAxis>(ByName("CRV_FIXLIST").X);
        Assert.Equal(["15", "30", "60"], fixListX.Labels);
        Assert.Equal([15.0, 30.0, 60.0], fixListX.NumericValues);

        // Raw-shown maps have Identity scale, empty unit, decimals 0, and raw limits
        MapEntry valCurved = ByName("VAL_CURVED");
        Assert.Equal(LinearScale.Identity, valCurved.Scale);
        Assert.Equal(0.0, valCurved.Min);
        Assert.Equal(255.0, valCurved.Max);
        Assert.NotEmpty(valCurved.Notes);

        MapEntry valVerb = ByName("VAL_VERB");
        Assert.Equal(LinearScale.Identity, valVerb.Scale);
        Assert.Equal(0.0, valVerb.Min);
        Assert.Equal(1.0, valVerb.Max);

        // 1-row MAP with stored BIN Y-axis stays Shape.Map (not downgraded to Curve)
        MapEntry oneRow = ByName("MAP_ONEROW");
        Assert.Equal(Shape.Map, oneRow.Shape);
        Assert.Equal(1, oneRow.Rows);
        Assert.Equal(2, oneRow.Cols);
        Assert.IsType<DataAxis>(oneRow.Y);

        // STD_AXIS with TAB_VERB falls back to LabelAxis with text labels
        LabelAxis verbAxis = Assert.IsType<LabelAxis>(ByName("CRV_NONLIN_AXIS").X);
        Assert.Equal(["OFF", "ON"], verbAxis.Labels);
        Assert.Null(verbAxis.NumericValues);

        // Skipped items have explicit reasons
        Assert.Contains(pack.Skipped, s => s.Name == "VAL_BITFIELD" && s.Reason.Contains("bitfield"));
        Assert.Contains(pack.Skipped, s => s.Name == "VAL_ASCII" && s.Reason.Contains("ASCII"));
        Assert.Contains(pack.Skipped, s => s.Name == "VAL_CUBOID" && s.Reason.Contains("Cuboid"));

        // Strict EPK mismatch fails
        byte[] wrongEpkBin = (byte[])bin.Clone();
        wrongEpkBin[0x10] ^= 0x01;
        A2lReadResult wrongEpk = A2lReader.Read(a2lBytes, wrongEpkBin);
        Assert.False(wrongEpk.IsSuccess);
        Assert.Contains("wrong BIN", wrongEpk.Error!);

        // Strict empty EPK fails
        string emptyEpkA2l = a2lText.Replace("EPK \"TEST/EPK/1\"", "EPK \"\"");
        A2lReadResult emptyEpk = A2lReader.Read(Encoding.UTF8.GetBytes(emptyEpkA2l), bin);
        Assert.False(emptyEpk.IsSuccess);
        Assert.Contains("EPK is empty", emptyEpk.Error!);

        // Strict wrong BIN size fails
        byte[] shortBin = bin[..0x180];
        A2lReadResult wrongLen = A2lReader.Read(a2lBytes, shortBin);
        Assert.False(wrongLen.IsSuccess);
        Assert.Contains("bytes", wrongLen.Error!);
    }

    // Big-endian (MSB_FIRST) MED9.1-style A2L + BIN + round-trip through XDF and KP

    [Fact]
    public void ReadsBigEndianMed9StyleA2lAndRoundTripsThroughXdfAndKp()
    {
        // MED9.1 style: EPROM segments, ROM base 0x0, calibration at 0x100..0x200
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("MED91/BE/01").CopyTo(bin, 0x20);

        // 0x100: BE_SCALAR (SWORD BE = -1234 -> -1234 * 0.1 = -123.4)
        BinaryPrimitives.WriteInt16BigEndian(bin.AsSpan(0x100, 2), -1234);

        // 0x110: BE_MAP (UWORD nx=3, ny=2, 3 UWORD BE X [1000,2000,3000], 2 UWORD BE Y [25,50], 6 UWORD BE vals)
        BinaryPrimitives.WriteUInt16BigEndian(bin.AsSpan(0x110, 2), 3);
        BinaryPrimitives.WriteUInt16BigEndian(bin.AsSpan(0x112, 2), 2);
        BinaryPrimitives.WriteUInt16BigEndian(bin.AsSpan(0x114, 2), 1000);
        BinaryPrimitives.WriteUInt16BigEndian(bin.AsSpan(0x116, 2), 2000);
        BinaryPrimitives.WriteUInt16BigEndian(bin.AsSpan(0x118, 2), 3000);
        BinaryPrimitives.WriteUInt16BigEndian(bin.AsSpan(0x11A, 2), 25);
        BinaryPrimitives.WriteUInt16BigEndian(bin.AsSpan(0x11C, 2), 50);
        ushort[] vals = [100, 200, 300, 400, 500, 600];
        for (int i = 0; i < vals.Length; i++)
            BinaryPrimitives.WriteUInt16BigEndian(bin.AsSpan(0x11E + i * 2, 2), vals[i]);

        // 0x140: LE_OVERRIDE (per-characteristic BYTE_ORDER MSB_LAST override: UWORD LE = 0x1234 = 4660)
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x140, 2), 4660);

        const string a2lText = """
            /begin PROJECT MED9 ""
              /begin MODULE ECU ""
                /begin MOD_COMMON ""
                  BYTE_ORDER MSB_FIRST
                  ALIGNMENT_BYTE 1
                  ALIGNMENT_WORD 2
                  ALIGNMENT_LONG 4
                /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x20
                  EPK "MED91/BE/01"
                  /begin MEMORY_SEGMENT Code "" CODE EPROM EXTERN 0x0 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal "" DATA EPROM EXTERN 0x100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Sw FNC_VALUES 1 SWORD ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_Uw FNC_VALUES 1 UWORD ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_Map
                  NO_AXIS_PTS_X 1 UWORD
                  NO_AXIS_PTS_Y 2 UWORD
                  AXIS_PTS_X 3 UWORD INDEX_INCR DIRECT
                  AXIS_PTS_Y 4 UWORD INDEX_INCR DIRECT
                  FNC_VALUES 5 UWORD ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%6.0" "" /end COMPU_METHOD
                /begin COMPU_METHOD cm_tenth "" LINEAR "%6.1" "deg" COEFFS_LINEAR 0.1 0.0 /end COMPU_METHOD
                /begin CHARACTERISTIC BE_SCALAR "Ignition offset" VALUE 0x100 RL_Sw 0 cm_tenth -500 500 /end CHARACTERISTIC
                /begin CHARACTERISTIC BE_MAP "Main spark" MAP 0x110 RL_Map 0 cm_tenth 0 100
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 8 0 8000 /end AXIS_DESCR
                  /begin AXIS_DESCR STD_AXIS load cm_id 8 0 100 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC LE_OVERRIDE "LE scalar" VALUE 0x140 RL_Uw 0 cm_id 0 65535
                  BYTE_ORDER MSB_LAST
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult read = A2lReader.Read(Encoding.UTF8.GetBytes(a2lText), bin);
        Assert.True(read.IsSuccess, read.Error);
        Assert.True(read.Layout!.IsBigEndian);
        Assert.Equal(3, read.Pack!.Maps.Count);

        MapEntry scalar = read.Pack.Maps.Single(m => m.Name == "BE_SCALAR");
        Assert.Equal(CellType.U16Hi, scalar.Cell);
        Assert.True(scalar.Signed);
        Assert.Equal(-123.4, scalar.TryReadPhysicalValues(bin)![0], precision: 9);

        MapEntry map = read.Pack.Maps.Single(m => m.Name == "BE_MAP");
        Assert.Equal(CellType.U16Hi, map.Cell);
        Assert.Equal(CellType.U16Hi, Assert.IsType<DataAxis>(map.X).Cell);
        Assert.Equal(CellType.U16Hi, Assert.IsType<DataAxis>(map.Y).Cell);
        Assert.Equal([10.0, 20.0, 30.0, 40.0, 50.0, 60.0], map.TryReadPhysicalValues(bin)!);

        MapEntry leOv = read.Pack.Maps.Single(m => m.Name == "LE_OVERRIDE");
        Assert.Equal(CellType.U16Lo, leOv.Cell);
        Assert.Equal([4660.0], leOv.TryReadPhysicalValues(bin)!);

        // Round-trip through XDF
        WriteResult xdf = XdfCodec.Write(read.Pack, new XdfWriteOptions { Title = "MED9", BinSize = (uint)bin.Length, VerifyBin = bin });
        Assert.True(xdf.IsSuccess, xdf.Error);
        ReadResult xdfBack = XdfCodec.Read(xdf.Bytes!, bin.Length);
        Assert.True(xdfBack.IsSuccess, xdfBack.Error);
        Assert.Equal(3, xdfBack.Pack!.Maps.Count);
        Assert.Equal(-123.4, xdfBack.Pack.Maps.Single(m => m.Name == "BE_SCALAR").TryReadPhysicalValues(bin)![0], precision: 9);
        Assert.Equal([10.0, 20.0, 30.0, 40.0, 50.0, 60.0], xdfBack.Pack.Maps.Single(m => m.Name == "BE_MAP").TryReadPhysicalValues(bin)!);

        // Round-trip through KP 292 with VerifyBin
        KpWriteResult kp = KpCodec.Write292(read.Pack, new KpWriteOptions("MED9", (uint)bin.Length, KpNaming.DescriptionAsName, bin));
        Assert.True(kp.IsSuccess, kp.Error);
        Assert.Equal(3, kp.MapsWritten);
        Assert.Empty(kp.Skipped);
        ReadResult kpBack = KpCodec.Read(kp.Bytes, bin.Length);
        Assert.True(kpBack.IsSuccess, kpBack.Error);
        Assert.Equal(3, kpBack.Pack!.Maps.Count);
        Assert.Equal([10.0, 20.0, 30.0, 40.0, 50.0, 60.0], kpBack.Pack.Maps.Single(m => m.Id == "BE_MAP").TryReadPhysicalValues(bin)!);
    }

    // Multi-segment calibration A2L (2 separate DATA FLASH segments)

    [Fact]
    public void ResolvesMapsAcrossMultipleDataFlashCalibrationSegments()
    {
        // Flash layout:
        // 0x80000000..0x80000080 CODE FLASH
        // 0x80000080..0x80000100 DATA FLASH (CalA)
        // 0x80000100..0x80000180 CODE FLASH
        // 0x80000180..0x80000200 DATA FLASH (CalB)
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("MULTI_SEG").CopyTo(bin, 0x10);
        bin[0x90] = 11; // in CalA
        bin[0x120] = 22; // in middle CODE segment (non-calibration)
        bin[0x190] = 33; // in CalB

        const string a2lText = """
            /begin PROJECT MultiSeg ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "MULTI_SEG"
                  /begin MEMORY_SEGMENT Code1 "" CODE FLASH INTERN 0x80000000 0x80 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT CalA "" DATA FLASH INTERN 0x80000080 0x80 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Code2 "" CODE FLASH INTERN 0x80000100 0x80 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT CalB "" DATA FLASH INTERN 0x80000180 0x80 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC IN_CAL_A "" VALUE 0x80000090 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
                /begin CHARACTERISTIC IN_CODE "" VALUE 0x80000120 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
                /begin CHARACTERISTIC IN_CAL_B "" VALUE 0x80000190 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        byte[] a2lBytes = Encoding.UTF8.GetBytes(a2lText);
        A2lReadResult calOnly = A2lReader.Read(a2lBytes, bin);
        Assert.True(calOnly.IsSuccess, calOnly.Error);
        Assert.Equal(2, calOnly.Layout!.CalibrationSegments.Count);
        Assert.Equal((0x8000_0080u, 0x8000_0100ul), calOnly.Layout.CalibrationSegments[0]);
        Assert.Equal((0x8000_0180u, 0x8000_0200ul), calOnly.Layout.CalibrationSegments[1]);
        Assert.Equal(["IN_CAL_A", "IN_CAL_B"], calOnly.Pack!.Maps.Select(m => m.Name).ToArray());
        Assert.Single(calOnly.Skipped);
        Assert.Equal("IN_CODE", calOnly.Skipped[0].Name);
        Assert.Contains("outside the calibration area", calOnly.Skipped[0].Reason);

        // With IncludeNonCalibrationFlash = true, IN_CODE is included as well
        A2lReadResult allFlash = A2lReader.Read(a2lBytes, bin, new A2lOptions(IncludeNonCalibrationFlash: true));
        Assert.True(allFlash.IsSuccess, allFlash.Error);
        Assert.Equal(["IN_CAL_A", "IN_CODE", "IN_CAL_B"], allFlash.Pack!.Maps.Select(m => m.Name).ToArray());
        Assert.Empty(allFlash.Skipped);
    }

    // IEEE-754 float (FLOAT32_IEEE) characteristic & axis round-trip through XDF and KP

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsFloat32CharacteristicAndAxisAndRoundTripsThroughXdfAndKp(bool bigEndian)
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("FLT32").CopyTo(bin, 0x10);

        void WriteF32(int offset, float v)
        {
            if (bigEndian)
                BinaryPrimitives.WriteSingleBigEndian(bin.AsSpan(offset, 4), v);
            else
                BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(offset, 4), v);
        }

        void WriteU16(int offset, ushort v)
        {
            if (bigEndian)
                BinaryPrimitives.WriteUInt16BigEndian(bin.AsSpan(offset, 2), v);
            else
                BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(offset, 2), v);
        }

        // 0x100: FLT_VAL (1 FLOAT32_IEEE = 14.7f)
        WriteF32(0x100, 14.7f);

        // 0x110: FLT_CRV (UWORD count=3 at 0x110, align FLOAT32_IEEE -> 0x114, 3 floats X, 3 floats Z)
        WriteU16(0x110, 3);
        WriteF32(0x114, 1000.5f);
        WriteF32(0x118, 2500.25f);
        WriteF32(0x11C, 6000.0f);
        WriteF32(0x120, 0.85f);
        WriteF32(0x124, 0.92f);
        WriteF32(0x128, 1.05f);

        string byteOrder = bigEndian ? "MSB_FIRST" : "MSB_LAST";
        string a2lText = $$"""
            /begin PROJECT Flt ""
              /begin MODULE ECU ""
                /begin MOD_COMMON ""
                  BYTE_ORDER {{byteOrder}}
                  ALIGNMENT_BYTE 1
                  ALIGNMENT_WORD 2
                  ALIGNMENT_LONG 4
                  ALIGNMENT_FLOAT32_IEEE 4
                /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "FLT32"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_F32 FNC_VALUES 1 FLOAT32_IEEE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_F32Crv
                  NO_AXIS_PTS_X 1 UWORD
                  AXIS_PTS_X 2 FLOAT32_IEEE INDEX_INCR DIRECT
                  FNC_VALUES 3 FLOAT32_IEEE ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%6.3" "lam" /end COMPU_METHOD
                /begin CHARACTERISTIC FLT_VAL "Target AFR" VALUE 0x80000100 RL_F32 0 cm_id 10.0 20.0 /end CHARACTERISTIC
                /begin CHARACTERISTIC FLT_CRV "Lambda curve" CURVE 0x80000110 RL_F32Crv 0 cm_id 0.5 1.5
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 8 0 8000 /end AXIS_DESCR
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult read = A2lReader.Read(Encoding.UTF8.GetBytes(a2lText), bin);
        Assert.True(read.IsSuccess, read.Error);
        CellType expectedCell = bigEndian ? CellType.F32Hi : CellType.F32Lo;

        MapEntry val = read.Pack!.Maps.Single(m => m.Name == "FLT_VAL");
        Assert.Equal(expectedCell, val.Cell);
        Assert.Equal(14.7f, val.TryReadPhysicalValues(bin)![0], precision: 5);

        MapEntry crv = read.Pack.Maps.Single(m => m.Name == "FLT_CRV");
        Assert.Equal(expectedCell, crv.Cell);
        Assert.Equal(0x120, crv.Offset);
        DataAxis crvX = Assert.IsType<DataAxis>(crv.X);
        Assert.Equal(expectedCell, crvX.Cell);
        Assert.Equal(0x114, crvX.Offset);

        // XDF round-trip
        WriteResult xdf = XdfCodec.Write(read.Pack, new XdfWriteOptions { Title = "FLT", BinSize = (uint)bin.Length, VerifyBin = bin });
        Assert.True(xdf.IsSuccess, xdf.Error);
        ReadResult xdfBack = XdfCodec.Read(xdf.Bytes!, bin.Length);
        Assert.True(xdfBack.IsSuccess, xdfBack.Error);
        Assert.Equal(2, xdfBack.Pack!.Maps.Count);
        Assert.Equal(expectedCell, xdfBack.Pack.Maps.Single(m => m.Name == "FLT_CRV").Cell);
        Assert.Equal(0.92f, xdfBack.Pack.Maps.Single(m => m.Name == "FLT_CRV").TryReadPhysicalValues(bin)![1], precision: 5);

        // KP round-trip with VerifyBin
        KpWriteResult kp = KpCodec.Write292(read.Pack, new KpWriteOptions("FLT", (uint)bin.Length, KpNaming.AsIs, bin));
        Assert.True(kp.IsSuccess, kp.Error);
        Assert.Equal(2, kp.MapsWritten);
        ReadResult kpBack = KpCodec.Read(kp.Bytes, bin.Length);
        Assert.True(kpBack.IsSuccess, kpBack.Error);
        Assert.Equal(expectedCell, kpBack.Pack!.Maps.Single(m => m.Name == "FLT_CRV").Cell);
        Assert.Equal(14.7f, kpBack.Pack.Maps.Single(m => m.Name == "FLT_VAL").TryReadPhysicalValues(bin)![0], precision: 5);
    }

    // Relaxed BIN match & ManualRomBaseOverride

    [Fact]
    public void RelaxedModeAndManualRomBaseAcceptPartialBinAndMismatchedEpk()
    {
        // Partial calibration-only BIN (0x80 bytes starting at ECU 0x80040000) with different EPK and shorter size.
        byte[] partialBin = new byte[0x80];
        partialBin[0x10] = 55; // 0x80040010 -> in BIN

        const string a2lText = """
            /begin PROJECT Partial ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EXPECTED_EPK"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x40000 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal "" DATA FLASH INTERN 0x80040000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC FITS_IN_PARTIAL "" VALUE 0x80040010 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
                /begin CHARACTERISTIC PAST_END_OF_BIN "" VALUE 0x800400C0 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        byte[] a2lBytes = Encoding.UTF8.GetBytes(a2lText);

        // Strict fails on size/EPK
        Assert.False(A2lReader.Read(a2lBytes, partialBin).IsSuccess);

        // Relaxed with ManualRomBaseOverride = 0x80040000 succeeds, maps 0x80040010 -> 0x10, skips 0x800400C0
        A2lReadResult relaxed = A2lReader.Read(
            a2lBytes,
            partialBin,
            new A2lOptions(BinMatch: A2lBinMatch.Relaxed, ManualRomBaseOverride: 0x8004_0000));
        Assert.True(relaxed.IsSuccess, relaxed.Error);
        Assert.Equal(0x8004_0000u, relaxed.Layout!.RomBase);
        Assert.Single(relaxed.Pack!.Maps);
        Assert.Equal("FITS_IN_PARTIAL", relaxed.Pack.Maps[0].Name);
        Assert.Equal(0x10, relaxed.Pack.Maps[0].Offset);
        Assert.Equal([55.0], relaxed.Pack.Maps[0].TryReadPhysicalValues(partialBin));

        Assert.Single(relaxed.Skipped);
        Assert.Equal("PAST_END_OF_BIN", relaxed.Skipped[0].Name);
        Assert.Contains("past the end of the BIN", relaxed.Skipped[0].Reason);

        // Segment-less A2L in Relaxed mode with ManualRomBaseOverride
        const string noSegA2l = """
            /begin PROJECT NoSeg ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC SOLO "" VALUE 0x80040010 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;
        Assert.False(A2lReader.Read(Encoding.UTF8.GetBytes(noSegA2l), partialBin).IsSuccess);
        A2lReadResult noSegOk = A2lReader.Read(
            Encoding.UTF8.GetBytes(noSegA2l),
            partialBin,
            new A2lOptions(A2lBinMatch.Relaxed, ManualRomBaseOverride: 0x8004_0000));
        Assert.True(noSegOk.IsSuccess, noSegOk.Error);
        Assert.Single(noSegOk.Pack!.Maps);
        Assert.Equal([55.0], noSegOk.Pack.Maps[0].TryReadPhysicalValues(partialBin));
    }

    // End-to-end A2L -> XDF and A2L -> KP verified with readers

    [Fact]
    public void EndToEndA2lToXdfAndA2lToKpPreserveAllMapsAxesAndCellValues()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("E2E/1").CopyTo(bin, 0x08);

        // 0x100: scalar
        bin[0x100] = 100;
        // 0x110: curve with FIX_AXIS_PAR_DIST
        bin[0x110] = 10;
        bin[0x111] = 20;
        bin[0x112] = 30;
        // 0x120: 2x3 column-major map with STD_AXIS X & Y
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x120, 2), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x122, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x124, 2), 1000);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x126, 2), 2000);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x128, 2), 3000);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x12A, 2), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x12C, 2), 80);
        for (int i = 0; i < 6; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x12E + i * 2, 2), (ushort)((i + 1) * 100));

        const string a2lText = """
            /begin PROJECT E2E ""
              /begin MODULE M ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST ALIGNMENT_BYTE 1 ALIGNMENT_WORD 2 ALIGNMENT_LONG 4 /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000008
                  EPK "E2E/1"
                  /begin MEMORY_SEGMENT C "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT D "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT MapCol
                  NO_AXIS_PTS_X 1 UWORD
                  NO_AXIS_PTS_Y 2 UWORD
                  AXIS_PTS_X 3 UWORD INDEX_INCR DIRECT
                  AXIS_PTS_Y 4 UWORD INDEX_INCR DIRECT
                  FNC_VALUES 5 UWORD COLUMN_DIR DIRECT
                /end RECORD_LAYOUT
                /begin COMPU_METHOD id "" IDENTICAL "%6.0" "" /end COMPU_METHOD
                /begin COMPU_METHOD half "" LINEAR "%6.2" "Nm" COEFFS_LINEAR 0.5 0 /end COMPU_METHOD
                /begin CHARACTERISTIC S1 "Scalar one" VALUE 0x80000100 Ub 0 half 0 127.5 /end CHARACTERISTIC
                /begin CHARACTERISTIC C1 "Fix curve" CURVE 0x80000110 Ub 0 id 0 255
                  /begin AXIS_DESCR FIX_AXIS gear id 3 1 3 FIX_AXIS_PAR_DIST 1 1 3 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC M1 "Torque map" MAP 0x80000120 MapCol 0 half 0 500
                  /begin AXIS_DESCR STD_AXIS rpm id 8 0 8000 /end AXIS_DESCR
                  /begin AXIS_DESCR STD_AXIS load id 8 0 100 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin FUNCTION Fuel "" /begin DEF_CHARACTERISTIC S1 C1 M1 /end DEF_CHARACTERISTIC /end FUNCTION
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult a2l = A2lReader.Read(Encoding.UTF8.GetBytes(a2lText), bin);
        Assert.True(a2l.IsSuccess, a2l.Error);

        // A2L -> XDF -> Read
        WriteResult xdfOut = XdfCodec.Write(a2l.Pack!, new XdfWriteOptions { Title = "E2E", BinSize = (uint)bin.Length, VerifyBin = bin });
        Assert.True(xdfOut.IsSuccess, xdfOut.Error);
        ReadResult xdfRead = XdfCodec.Read(xdfOut.Bytes!, bin.Length);
        Assert.True(xdfRead.IsSuccess, xdfRead.Error);
        Assert.Empty(xdfRead.Skipped);
        Assert.Equal(3, xdfRead.Pack!.Maps.Count);
        foreach (MapEntry orig in a2l.Pack!.Maps)
        {
            MapEntry got = xdfRead.Pack.Maps.Single(m => m.Name == orig.Name);
            Assert.Equal(orig.Shape, got.Shape);
            Assert.Equal(orig.Offset, got.Offset);
            Assert.Equal(orig.Rows, got.Rows);
            Assert.Equal(orig.Cols, got.Cols);
            Assert.Equal(orig.ColumnMajor, got.ColumnMajor);
            Assert.Equal(orig.Folder, got.Folder);
            Assert.Equal(orig.TryReadPhysicalValues(bin), got.TryReadPhysicalValues(bin));
        }

        // A2L -> KP 292 -> Read (with VerifyBin)
        KpWriteResult kpOut = KpCodec.Write292(a2l.Pack, new KpWriteOptions("E2E", (uint)bin.Length, KpNaming.DescriptionAsName, bin));
        Assert.True(kpOut.IsSuccess, kpOut.Error);
        Assert.Equal(3, kpOut.MapsWritten);
        Assert.Equal(1, kpOut.FreeEditableAxes); // C1's FIX_AXIS
        Assert.Equal(0, kpOut.OrdinalFallbackAxes);
        Assert.Empty(kpOut.Skipped);

        ReadResult kpRead = KpCodec.Read(kpOut.Bytes, bin.Length);
        Assert.True(kpRead.IsSuccess, kpRead.Error);
        Assert.Equal(3, kpRead.Pack!.Maps.Count);
        MapEntry kpM1 = kpRead.Pack.Maps.Single(m => m.Id == "M1");
        Assert.Equal("Torque map", kpM1.Name);
        Assert.True(kpM1.ColumnMajor);
        Assert.Equal([50.0, 100.0, 150.0, 200.0, 250.0, 300.0], kpM1.TryReadPhysicalValues(bin));
    }

    // Malformed A2Ls and boundary cases through A2lReader.Read

    [Fact]
    public void RejectsMalformedA2lsAndSafelySkipsCraftedEdgeCases()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("SAFE").CopyTo(bin, 0x10);

        string[] malformed =
        [
            "",
            "/begin PROJECT P \"\" /begin MODULE M \"\"",
            "/begin PROJECT P \"\" /begin MODULE M \"\" /end PROJECT",
            "/end MODULE",
            "/begin PROJECT P \"unclosed string",
            "/begin PROJECT P \"\" /* unclosed comment",
            "/begin PROJECT P \"\" /begin MODULE M \"\" /begin IF_DATA X /begin Y /end Z /end IF_DATA /end MODULE /end PROJECT",
            "/begin PROJECT P \"\" /begin MODULE M \"\" /begin MOD_COMMON \"\" ALIGNMENT_WORD 0 /end MOD_COMMON /end MODULE /end PROJECT",
            "/begin PROJECT P \"\" /begin MODULE M \"\" /begin MOD_PAR \"\" ADDR_EPK 0x10 ADDR_EPK 0x20 /end MOD_PAR /end MODULE /end PROJECT",
            "/begin PROJECT P \"\" /begin MODULE M \"\" /begin MOD_PAR \"\" /begin MEMORY_SEGMENT A \"\" DATA FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT /begin MEMORY_SEGMENT B \"\" DATA FLASH INTERN 0x80000080 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT /end MOD_PAR /end MODULE /end PROJECT",
        ];

        foreach (string bad in malformed)
        {
            A2lReadResult r = A2lReader.Read(Encoding.UTF8.GetBytes(bad), bin);
            Assert.False(r.IsSuccess, $"Expected failure for: {bad}");
            Assert.False(string.IsNullOrWhiteSpace(r.Error));
        }

        // Empty BIN fails cleanly
        Assert.False(A2lReader.Read(Encoding.UTF8.GetBytes("/begin PROJECT P \"\" /end PROJECT"), []).IsSuccess);

        // Crafted characteristic edge cases: skipped cleanly, never throw or OOM
        const string edgeCasesA2l = """
            /begin PROJECT Edge ""
              /begin MODULE M ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "SAFE"
                  /begin MEMORY_SEGMENT C "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT D "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT Counted NO_AXIS_PTS_X 1 UBYTE FNC_VALUES 2 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT LateAx AXIS_PTS_X 1 UBYTE INDEX_INCR DIRECT NO_AXIS_PTS_X 2 UBYTE /end RECORD_LAYOUT
                /begin COMPU_METHOD id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin COMPU_METHOD zero_slope "" LINEAR "%4.1" "" COEFFS_LINEAR 0 5 /end COMPU_METHOD
                /begin COMPU_METHOD inf_range "" LINEAR "%4.1" "" COEFFS_LINEAR 1e307 0 /end COMPU_METHOD
                /begin AXIS_PTS AX_LATE "" 0x80000100 n LateAx 0 id 4 0 255 /end AXIS_PTS
                /begin CHARACTERISTIC HUGE_BLK "" VAL_BLK 0x80000100 Ub 0 id 0 255 NUMBER 4000000000 /end CHARACTERISTIC
                /begin CHARACTERISTIC ZERO_BLK "" VAL_BLK 0x80000100 Ub 0 id 0 255 MATRIX_DIM 0 0 0 /end CHARACTERISTIC
                /begin CHARACTERISTIC BAD_MDIM "" VAL_BLK 0x80000100 Ub 0 id 0 255 MATRIX_DIM 4 0 2 /end CHARACTERISTIC
                /begin CHARACTERISTIC HUGE_FIX "" CURVE 0x80000100 Ub 0 id 0 255
                  /begin AXIS_DESCR FIX_AXIS n id 5000 0 5000 FIX_AXIS_PAR_DIST 0 1 5000 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC UPSIDE_DOWN "" VALUE 0x80000100 Ub 0 id 100 10 /end CHARACTERISTIC
                /begin CHARACTERISTIC FLAT_LINE "" VALUE 0x80000100 Ub 0 zero_slope 0 10 /end CHARACTERISTIC
                /begin CHARACTERISTIC OVERFLOW_RANGE "" VALUE 0x80000100 Ub 0 inf_range 0 10 /end CHARACTERISTIC
                /begin CHARACTERISTIC BAD_COUNT_FIX "" CURVE 0x80000100 Counted 0 id 0 255
                  /begin AXIS_DESCR FIX_AXIS n id 2 0 10 FIX_AXIS_PAR 0 0 2 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC BAD_COM "" CURVE 0x80000100 Ub 0 id 0 255
                  /begin AXIS_DESCR COM_AXIS n id 4 0 255 AXIS_PTS_REF AX_LATE /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC VALID_CTRL "" VALUE 0x80000110 Ub 0 id 0 255 /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult edge = A2lReader.Read(Encoding.UTF8.GetBytes(edgeCasesA2l), bin);
        Assert.True(edge.IsSuccess, edge.Error);
        Assert.Single(edge.Pack!.Maps);
        Assert.Equal("VALID_CTRL", edge.Pack.Maps[0].Name);
        Assert.Equal(9, edge.Skipped.Count);
    }

    [Fact]
    public void UsesAsap2DefaultAlignmentsWhenModCommonIsOmitted()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);
        bin[0x100] = 2; // count
        bin[0x101] = 0xAA; // 1-byte pad to align UWORD to 2-byte boundary
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x102, 2), 1000);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x104, 2), 2000);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x106, 2), 50);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x108, 2), 60);

        const string a2l = """
            ASAP2_VERSION 1 61
            /begin PROJECT P ""
              /begin MODULE M ""
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT C "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT D "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Crv
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X 2 UWORD INDEX_INCR DIRECT
                  FNC_VALUES 3 UWORD ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin COMPU_METHOD id "" IDENTICAL "%6.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC CRV_ALIGN "" CURVE 0x80000100 RL_Crv 0 id 0 65535
                  /begin AXIS_DESCR STD_AXIS x id 8 0 65535 /end AXIS_DESCR
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(a2l), bin);
        Assert.True(res.IsSuccess, res.Error);
        MapEntry crv = Assert.Single(res.Pack!.Maps);
        DataAxis x = Assert.IsType<DataAxis>(crv.X);
        Assert.Equal(0x102, x.Offset);
        Assert.Equal(0x106, crv.Offset);
        Assert.Equal([50.0, 60.0], crv.TryReadPhysicalValues(bin));
    }

    [Fact]
    public void PartialRecordLayoutAlignmentMergesWithModCommonAndRejectsZero()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);
        bin[0x100] = 2; // UBYTE count
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x101, 2), 1000);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x103, 2), 2000);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x105, 2), 111);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x107, 2), 222);

        const string a2l = """
            /begin PROJECT P ""
              /begin MODULE M ""
                /begin MOD_COMMON ""
                  BYTE_ORDER MSB_LAST
                  ALIGNMENT_BYTE 1
                  ALIGNMENT_WORD 1
                  ALIGNMENT_LONG 1
                /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT C "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT D "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_PackedOverride
                  ALIGNMENT_LONG 4
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X 2 UWORD INDEX_INCR DIRECT
                  FNC_VALUES 3 UWORD ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin COMPU_METHOD id "" IDENTICAL "%6.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC CRV_PACKED "" CURVE 0x80000100 RL_PackedOverride 0 id 0 65535
                  /begin AXIS_DESCR STD_AXIS x id 8 0 65535 /end AXIS_DESCR
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(a2l), bin);
        Assert.True(res.IsSuccess, res.Error);
        MapEntry crv = Assert.Single(res.Pack!.Maps);
        DataAxis x = Assert.IsType<DataAxis>(crv.X);
        Assert.Equal(0x101, x.Offset);
        Assert.Equal(0x105, crv.Offset);
        Assert.Equal([111.0, 222.0], crv.TryReadPhysicalValues(bin));

        string zeroAlignA2l = a2l.Replace("ALIGNMENT_LONG 4", "ALIGNMENT_WORD 0");
        A2lReadResult zeroRes = A2lReader.Read(Encoding.UTF8.GetBytes(zeroAlignA2l), bin);
        Assert.False(zeroRes.IsSuccess);
        Assert.Contains("alignment cannot be 0", zeroRes.Error);
    }

    [Fact]
    public void RecordLayoutReservedAcceptsAsap2DataSizeTokens()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);
        // 0x100: BYTE (1), pad 1 -> 0x102: WORD (2) -> 0x104: LONG (4) -> 0x108: value 42
        bin[0x108] = 42;

        const string a2l = """
            /begin PROJECT P ""
              /begin MODULE M ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT C "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT D "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Res
                  RESERVED 1 BYTE
                  RESERVED 2 WORD
                  RESERVED 3 LONG
                  FNC_VALUES 4 UBYTE ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin COMPU_METHOD id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC VAL1 "" VALUE 0x80000100 RL_Res 0 id 0 255 /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(a2l), bin);
        Assert.True(res.IsSuccess, res.Error);
        MapEntry m = Assert.Single(res.Pack!.Maps);
        Assert.Equal(0x108, m.Offset);
        Assert.Equal([42.0], m.TryReadPhysicalValues(bin));

        // Non-RESERVED items still reject unsigned-ambiguous datasize tokens like WORD.
        string badFnc = a2l.Replace("FNC_VALUES 4 UBYTE", "FNC_VALUES 4 WORD");
        Assert.False(A2lReader.Read(Encoding.UTF8.GetBytes(badFnc), bin).IsSuccess);
    }

    [Fact]
    public void ParsesHexLiteralsNegativeFixAxisShiftHighDimMatrixAndInt64MinValue()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);
        bin[0x100] = 1;
        bin[0x104] = 10;
        bin[0x105] = 20;
        bin[0x106] = 30;
        bin[0x107] = 40;

        const string a2l = """
            /begin PROJECT P ""
              /begin MODULE M ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT C "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT D "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD id "" IDENTICAL "%6.2" "" /end COMPU_METHOD
                /begin COMPU_VTAB vt "" TAB_VERB 2 0x00 "OFF" 0x01 "ON" /end COMPU_VTAB
                /begin COMPU_VTAB_RANGE vtr "" 1 -0x10 0xFF "ALL" /end COMPU_VTAB_RANGE
                /begin COMPU_TAB ct "" TAB_INTP 2 0x00 0.0 0xFF 100.0 /end COMPU_TAB
                /begin COMPU_METHOD cm_vt "" TAB_VERB "%4.0" "" COMPU_TAB_REF vt /end COMPU_METHOD
                /begin COMPU_METHOD cm_vtr "" TAB_VERB "%4.0" "" COMPU_TAB_REF vtr /end COMPU_METHOD
                /begin COMPU_METHOD cm_ct "" TAB_INTP "%6.1" "" COMPU_TAB_REF ct /end COMPU_METHOD
                /begin CHARACTERISTIC VAL_HEX "" VALUE 0x80000100 RL_Ub 0 id -0x10 0xFF
                  SYMBOL_LINK "sym_dec" -9223372036854775808
                /end CHARACTERISTIC
                /begin CHARACTERISTIC VAL_VT "" VALUE 0x80000100 RL_Ub 0 cm_vt 0x0 0x1
                  SYMBOL_LINK "sym_hex" -0x8000000000000000
                /end CHARACTERISTIC
                /begin CHARACTERISTIC VAL_VTR "" VALUE 0x80000100 RL_Ub 0 cm_vtr 0 0xFF /end CHARACTERISTIC
                /begin CHARACTERISTIC VAL_CT "" VALUE 0x80000100 RL_Ub 0 cm_ct 0 100 /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_NEG_SHIFT "" CURVE 0x80000104 RL_Ub 0 id 0 255
                  /begin AXIS_DESCR FIX_AXIS x id 4 0 10 FIX_AXIS_PAR 0x00 -1 4 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CUBE4_EX "" CUBE_4 0x80000110 RL_Ub 0 id 0 255
                  MATRIX_DIM 2 2 2 2
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CUBE5_EX "" CUBE_5 0x80000120 RL_Ub 0 id 0 255
                  MATRIX_DIM 2 2 2 2 2
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(a2l), bin);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(5, res.Pack!.Maps.Count);
        Assert.Equal(2, res.Skipped.Count); // CUBE_4 and CUBE_5 skipped cleanly

        MapEntry crv = res.Pack.Maps.Single(m => m.Name == "CRV_NEG_SHIFT");
        LabelAxis x = Assert.IsType<LabelAxis>(crv.X);
        Assert.Equal([0.0, 0.5, 1.0, 1.5], x.NumericValues);

        // Overflow past long.MinValue still fails cleanly.
        string badInt = a2l.Replace("-9223372036854775808", "-9223372036854775809");
        Assert.False(A2lReader.Read(Encoding.UTF8.GetBytes(badInt), bin).IsSuccess);
    }

    [Fact]
    public void PerTokenDecodingDoesNotStripLeadingBomBytesInsideStrings()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);
        bin[0x100] = 5;

        Encoding cp1252 = Encoding.GetEncoding(1252);

        // CP-1252 string with leading bytes 0xEF 0xBB 0xBF plus non-UTF-8 byte 0xB0 ("°")
        const string cp1252A2l = """
            /begin PROJECT P ""
              /begin MODULE M ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT C "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT D "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC C1 "ï»¿°C" VALUE 0x80000100 RL_Ub 0 id 0 255 /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult cpRes = A2lReader.Read(cp1252.GetBytes(cp1252A2l), bin);
        Assert.True(cpRes.IsSuccess, cpRes.Error);
        Assert.Equal("ï»¿°C", cpRes.Pack!.Maps[0].Description);

        // File-level UTF-8 BOM is still stripped, while a literal U+FEFF inside a UTF-8 string is preserved.
        string utf8A2l = cp1252A2l.Replace("\"ï»¿°C\"", "\"\uFEFFTorque\"");
        byte[] withFileBom = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(utf8A2l)];
        A2lReadResult utfRes = A2lReader.Read(withFileBom, bin);
        Assert.True(utfRes.IsSuccess, utfRes.Error);
        Assert.Equal("\uFEFFTorque", utfRes.Pack!.Maps[0].Description);
    }

    [Fact]
    public void FirstLayoutItemStartsAtExactDeclaredAddressWhileSubsequentItemsAlign()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);

        BinaryPrimitives.WriteUInt32LittleEndian(bin.AsSpan(0x102, 4), 0x11223344);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x106, 2), 0xAABB);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x111, 2), 0x1234);
        bin[0x113] = 0x99;

        // Shared AXIS_PTS at unaligned 0x122
        BinaryPrimitives.WriteUInt32LittleEndian(bin.AsSpan(0x122, 4), 100);
        BinaryPrimitives.WriteUInt32LittleEndian(bin.AsSpan(0x126, 4), 200);
        bin[0x140] = 10;
        bin[0x141] = 20;

        // Multi-item layout starting at 0x151: UBYTE count=2 at 0x151, UWORD axis aligned to 0x152, UWORD vals at 0x156
        bin[0x151] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x152, 2), 500);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x154, 2), 1000);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x156, 2), 77);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x158, 2), 88);

        const string a2l = """
            /begin PROJECT P ""
              /begin MODULE M ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT C "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT D "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_U32 FNC_VALUES 1 ULONG ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_U16 FNC_VALUES 1 UWORD ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_U8  FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_AxU32 AXIS_PTS_X 1 ULONG INDEX_INCR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_Crv
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X 2 UWORD INDEX_INCR DIRECT
                  FNC_VALUES 3 UWORD ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%6.0" "" /end COMPU_METHOD
                /begin AXIS_PTS AX_UNALIGNED "" 0x80000122 rpm RL_AxU32 0 cm_id 2 0 100000 /end AXIS_PTS
                /begin CHARACTERISTIC VAL_U32 "" VALUE 0x80000102 RL_U32 0 cm_id 0 4294967295 /end CHARACTERISTIC
                /begin CHARACTERISTIC VAL_U16 "" VALUE 0x80000111 RL_U16 0 cm_id 0 65535 /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_SHARED "" CURVE 0x80000140 RL_U8 0 cm_id 0 255
                  /begin AXIS_DESCR COM_AXIS rpm cm_id 2 0 100000 AXIS_PTS_REF AX_UNALIGNED /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_MULTI "" CURVE 0x80000151 RL_Crv 0 cm_id 0 65535
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 4 0 65535 /end AXIS_DESCR
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(a2l), bin);
        Assert.True(res.IsSuccess, res.Error);

        MapEntry u32 = res.Pack!.Maps.Single(m => m.Name == "VAL_U32");
        Assert.Equal(0x102, u32.Offset);
        Assert.Equal(0x11223344u, (uint)u32.TryReadPhysicalValues(bin)![0]);

        MapEntry u16 = res.Pack.Maps.Single(m => m.Name == "VAL_U16");
        Assert.Equal(0x111, u16.Offset);
        Assert.Equal(0x1234u, (uint)u16.TryReadPhysicalValues(bin)![0]);

        MapEntry shared = res.Pack.Maps.Single(m => m.Name == "CRV_SHARED");
        Assert.Equal(0x122, Assert.IsType<DataAxis>(shared.X).Offset);

        MapEntry multi = res.Pack.Maps.Single(m => m.Name == "CRV_MULTI");
        Assert.Equal(0x152, Assert.IsType<DataAxis>(multi.X).Offset);
        Assert.Equal(0x156, multi.Offset);
        Assert.Equal([77.0, 88.0], multi.TryReadPhysicalValues(bin));
    }

    [Fact]
    public void DecodesInheritedAndLocalDepositDifferenceAxesToFixedBreakpointsWithSummaryNote()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);

        // 0x100: STD_AXIS inheriting MOD_COMMON DEPOSIT DIFFERENCE: [100, 50, 50, 100] -> [100, 150, 200, 300]
        bin[0x100] = 4; bin[0x101] = 100; bin[0x102] = 50; bin[0x103] = 50; bin[0x104] = 100;
        bin[0x105] = 1; bin[0x106] = 2; bin[0x107] = 3; bin[0x108] = 4;

        // 0x120: AXIS_PTS inheriting MOD_COMMON DEPOSIT DIFFERENCE: [10, 20, 30] -> [10, 30, 60]
        bin[0x120] = 3; bin[0x121] = 10; bin[0x122] = 20; bin[0x123] = 30;
        bin[0x130] = 7; bin[0x131] = 8; bin[0x132] = 9;

        // 0x140: STD_AXIS explicitly overriding DEPOSIT ABSOLUTE: [10, 20] stays DataAxis
        bin[0x140] = 2; bin[0x141] = 10; bin[0x142] = 20;
        bin[0x143] = 5; bin[0x144] = 6;

        // 0x150: local DEPOSIT DIFFERENCE with linear compu (0.5 * raw - 10) on [10, 5, 5] -> raw [10, 15, 20] -> phys [-5, -2.5, 0]
        bin[0x150] = 3; bin[0x151] = 10; bin[0x152] = 5; bin[0x153] = 5;
        bin[0x154] = 1; bin[0x155] = 2; bin[0x156] = 3;

        // 0x160: F32 difference axis with NaN -> skipped cleanly
        bin[0x160] = 2;
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(0x164, 4), 10.0f);
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(0x168, 4), float.NaN);
        bin[0x16C] = 1; bin[0x16D] = 2;

        const string a2lInherited = """
            /begin PROJECT P ""
              /begin MODULE M ""
                /begin MOD_COMMON ""
                  BYTE_ORDER MSB_LAST
                  DEPOSIT DIFFERENCE
                /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT C "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT D "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Crv
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X 2 UBYTE INDEX_INCR DIRECT
                  FNC_VALUES 3 UBYTE ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_CrvF32
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X 2 FLOAT32_IEEE INDEX_INCR DIRECT
                  FNC_VALUES 3 UBYTE ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_Ax
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X 2 UBYTE INDEX_INCR DIRECT
                /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%6.0" "" /end COMPU_METHOD
                /begin COMPU_METHOD cm_lin "" LINEAR "%6.1" "degC" COEFFS_LINEAR 0.5 -10.0 /end COMPU_METHOD
                /begin AXIS_PTS AX_DIFF "" 0x80000120 rpm RL_Ax 0 cm_id 4 0 255 /end AXIS_PTS
                /begin CHARACTERISTIC CRV_STD_DIFF "" CURVE 0x80000100 RL_Crv 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 4 0 255 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_COM_DIFF "" CURVE 0x80000130 RL_Ub 0 cm_id 0 255
                  /begin AXIS_DESCR COM_AXIS rpm cm_id 4 0 255 AXIS_PTS_REF AX_DIFF /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_ABS_OVERRIDE "" CURVE 0x80000140 RL_Crv 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 4 0 255 DEPOSIT ABSOLUTE /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_NAN_DIFF "" CURVE 0x80000160 RL_CrvF32 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 4 0 255 /end AXIS_DESCR
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(a2lInherited), bin);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(3, res.Pack!.Maps.Count);
        Assert.Single(res.Skipped);
        Assert.Equal("CRV_NAN_DIFF", res.Skipped[0].Name);

        LabelAxis stdAxis = Assert.IsType<LabelAxis>(res.Pack.Maps.Single(m => m.Name == "CRV_STD_DIFF").X);
        Assert.Equal([100.0, 150.0, 200.0, 300.0], stdAxis.NumericValues);

        LabelAxis comAxis = Assert.IsType<LabelAxis>(res.Pack.Maps.Single(m => m.Name == "CRV_COM_DIFF").X);
        Assert.Equal([10.0, 30.0, 60.0], comAxis.NumericValues);

        DataAxis absAxis = Assert.IsType<DataAxis>(res.Pack.Maps.Single(m => m.Name == "CRV_ABS_OVERRIDE").X);
        Assert.Equal(0x141, absAxis.Offset);

        Assert.Contains("2 difference-encoded axes decoded to fixed breakpoints.", res.Notes);

        // Local DEPOSIT DIFFERENCE without MOD_COMMON DEPOSIT DIFFERENCE, with linear scaling applied after sum
        const string a2lLocal = """
            /begin PROJECT P ""
              /begin MODULE M ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT C "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT D "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Crv
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X 2 UBYTE INDEX_INCR DIRECT
                  FNC_VALUES 3 UBYTE ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%6.0" "" /end COMPU_METHOD
                /begin COMPU_METHOD cm_lin "" LINEAR "%6.1" "degC" COEFFS_LINEAR 0.5 -10.0 /end COMPU_METHOD
                /begin CHARACTERISTIC CRV_LOCAL_DIFF "" CURVE 0x80000150 RL_Crv 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS temp cm_lin 4 -40 150 DEPOSIT DIFFERENCE /end AXIS_DESCR
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult localRes = A2lReader.Read(Encoding.UTF8.GetBytes(a2lLocal), bin);
        Assert.True(localRes.IsSuccess, localRes.Error);
        LabelAxis localAx = Assert.IsType<LabelAxis>(Assert.Single(localRes.Pack!.Maps).X);
        Assert.Equal([-5.0, -2.5, 0.0], localAx.NumericValues);
        Assert.Equal("degC", localAx.Unit);
        Assert.Contains("1 difference-encoded axis decoded to fixed breakpoints.", localRes.Notes);
    }

    [Fact]
    public void AppliesModParEcuCalibrationOffsetSilentlyAndSkipsAddressOverflow()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);
        bin[0x100] = 11; // unshifted address
        bin[0x110] = 99; // shifted +0x10
        bin[0x120] = 50; // shifted axis at 0x110 + 0x10 = 0x120
        bin[0x121] = 60;
        bin[0x130] = 7;  // curve values at 0x120 + 0x10 = 0x130
        bin[0x131] = 8;

        const string a2lPos = """
            /begin PROJECT P ""
              /begin MODULE M ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  ECU_CALIBRATION_OFFSET 0x10
                  /begin MEMORY_SEGMENT C "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT D "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_Ax AXIS_PTS_X 1 UBYTE INDEX_INCR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin AXIS_PTS AX_OFF "" 0x80000110 rpm RL_Ax 0 id 2 0 255 /end AXIS_PTS
                /begin CHARACTERISTIC VAL_OFF "" VALUE 0x80000100 RL_Ub 0 id 0 255 /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_OFF "" CURVE 0x80000120 RL_Ub 0 id 0 255
                  /begin AXIS_DESCR COM_AXIS rpm id 2 0 255 AXIS_PTS_REF AX_OFF /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC VAL_OVERFLOW "" VALUE 0xFFFFFFF8 RL_Ub 0 id 0 255 /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult posRes = A2lReader.Read(Encoding.UTF8.GetBytes(a2lPos), bin);
        Assert.True(posRes.IsSuccess, posRes.Error);
        Assert.Equal(2, posRes.Pack!.Maps.Count);
        Assert.Single(posRes.Skipped);
        Assert.Equal("VAL_OVERFLOW", posRes.Skipped[0].Name);

        MapEntry val = posRes.Pack.Maps.Single(m => m.Name == "VAL_OFF");
        Assert.Equal(0x110, val.Offset);
        Assert.Equal([99.0], val.TryReadPhysicalValues(bin));
        Assert.DoesNotContain(posRes.Notes, n => n.Contains("OFFSET", StringComparison.OrdinalIgnoreCase));

        MapEntry crv = posRes.Pack.Maps.Single(m => m.Name == "CRV_OFF");
        Assert.Equal(0x130, crv.Offset);
        Assert.Equal(0x120, Assert.IsType<DataAxis>(crv.X).Offset);

        // Negative ECU_CALIBRATION_OFFSET and underflow below 0
        string a2lNeg = a2lPos
            .Replace("ECU_CALIBRATION_OFFSET 0x10", "ECU_CALIBRATION_OFFSET -0x10")
            .Replace("0x80000120 RL_Ub", "0x80000140 RL_Ub")
            .Replace("0x80000110 rpm", "0x80000130 rpm")
            .Replace("0x80000100 RL_Ub", "0x80000120 RL_Ub")
            .Replace("0xFFFFFFF8", "0x00000004");

        A2lReadResult negRes = A2lReader.Read(Encoding.UTF8.GetBytes(a2lNeg), bin);
        Assert.True(negRes.IsSuccess, negRes.Error);
        Assert.Equal(0x110, negRes.Pack!.Maps.Single(m => m.Name == "VAL_OFF").Offset);
        MapEntry negCrv = negRes.Pack.Maps.Single(m => m.Name == "CRV_OFF");
        Assert.Equal(0x130, negCrv.Offset);
        Assert.Equal(0x120, Assert.IsType<DataAxis>(negCrv.X).Offset);
        Assert.Single(negRes.Skipped);
        Assert.Equal("VAL_OVERFLOW", negRes.Skipped[0].Name);
    }

    [Fact]
    public void HonorsStaticAddressOffsetsAndStaticRecordLayoutForFncFirstAndStridedMaps()
    {
        byte[] bin = new byte[0x300];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);

        // 0x100: STATIC_ADDRESS_OFFSETS curve (Max=6, active=3): count at 0x100, 6 axis slots 0x102..0x10D, values at 0x10E
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x100, 2), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x102, 2), 1000);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x104, 2), 2000);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x106, 2), 3000);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x10E, 2), 11);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x110, 2), 22);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x112, 2), 33);

        // 0x120: STATIC_RECORD_LAYOUT FNC_VALUES before AXIS_PTS_X (Max=4, active=2): count 0x120, 4 val slots 0x122..0x129, axis at 0x12A
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x120, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x122, 2), 10);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x124, 2), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x12A, 2), 1000);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x12C, 2), 2000);

        // 0x140: STATIC_RECORD_LAYOUT 2D MAP ROW_DIR with active cols=2 < MaxX=4, rows=2 -> strided, must skip
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x140, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x142, 2), 2);

        // 0x180: STATIC_RECORD_LAYOUT 2D MAP COLUMN_DIR with active rows=2 < MaxY=4, cols=2 -> strided, must skip
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x180, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x182, 2), 2);

        // 0x1C0: STATIC_RECORD_LAYOUT 2D MAP ROW_DIR with full inner dim cols=2==MaxX, rows=2 < MaxY=4 -> contiguous, accepted
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x1C0, 2), 2); // nx=2 (==MaxX)
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x1C2, 2), 2); // ny=2 (<MaxY=4)
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x1C4, 2), 100);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x1C6, 2), 200);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x1C8, 2), 10);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x1CA, 2), 20);
        // 2 unused Y axis slots at 0x1CC..0x1CF, values start at 0x1D0
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x1D0, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x1D2, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x1D4, 2), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x1D6, 2), 4);

        const string a2l = """
            /begin PROJECT P ""
              /begin MODULE M ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT C "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT D "" DATA FLASH INTERN 0x80000100 0x200 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_StaticOff
                  STATIC_ADDRESS_OFFSETS
                  NO_AXIS_PTS_X 1 UWORD
                  AXIS_PTS_X    2 UWORD INDEX_INCR DIRECT
                  FNC_VALUES    3 UWORD ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_StaticFncFirst
                  STATIC_RECORD_LAYOUT
                  NO_AXIS_PTS_X 1 UWORD
                  FNC_VALUES    2 UWORD ROW_DIR DIRECT
                  AXIS_PTS_X    3 UWORD INDEX_INCR DIRECT
                /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_StaticMapRow
                  STATIC_RECORD_LAYOUT
                  NO_AXIS_PTS_X 1 UWORD
                  NO_AXIS_PTS_Y 2 UWORD
                  AXIS_PTS_X    3 UWORD INDEX_INCR DIRECT
                  AXIS_PTS_Y    4 UWORD INDEX_INCR DIRECT
                  FNC_VALUES    5 UWORD ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_StaticMapCol
                  STATIC_RECORD_LAYOUT
                  NO_AXIS_PTS_X 1 UWORD
                  NO_AXIS_PTS_Y 2 UWORD
                  AXIS_PTS_X    3 UWORD INDEX_INCR DIRECT
                  AXIS_PTS_Y    4 UWORD INDEX_INCR DIRECT
                  FNC_VALUES    5 UWORD COLUMN_DIR DIRECT
                /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%6.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC CRV_SAO "" CURVE 0x80000100 RL_StaticOff 0 cm_id 0 65535
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 6 0 8000 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_FNC_FIRST "" CURVE 0x80000120 RL_StaticFncFirst 0 cm_id 0 65535
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 4 0 8000 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC MAP_STRIDED_ROW "" MAP 0x80000140 RL_StaticMapRow 0 cm_id 0 65535
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 4 0 8000 /end AXIS_DESCR
                  /begin AXIS_DESCR STD_AXIS load cm_id 4 0 100 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC MAP_STRIDED_COL "" MAP 0x80000180 RL_StaticMapCol 0 cm_id 0 65535
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 4 0 8000 /end AXIS_DESCR
                  /begin AXIS_DESCR STD_AXIS load cm_id 4 0 100 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC MAP_CONTIGUOUS "" MAP 0x800001C0 RL_StaticMapRow 0 cm_id 0 65535
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 2 0 8000 /end AXIS_DESCR
                  /begin AXIS_DESCR STD_AXIS load cm_id 4 0 100 /end AXIS_DESCR
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(a2l), bin);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(3, res.Pack!.Maps.Count);
        Assert.Equal(2, res.Skipped.Count);

        MapEntry sao = res.Pack.Maps.Single(m => m.Name == "CRV_SAO");
        Assert.Equal(0x10E, sao.Offset);
        Assert.Equal([11.0, 22.0, 33.0], sao.TryReadPhysicalValues(bin));

        MapEntry fncFirst = res.Pack.Maps.Single(m => m.Name == "CRV_FNC_FIRST");
        Assert.Equal(0x12A, Assert.IsType<DataAxis>(fncFirst.X).Offset);

        MapEntry contig = res.Pack.Maps.Single(m => m.Name == "MAP_CONTIGUOUS");
        Assert.Equal(0x1D0, contig.Offset);
        Assert.Equal([1.0, 2.0, 3.0, 4.0], contig.TryReadPhysicalValues(bin));

        Assert.Contains(res.Skipped, s => s.Name == "MAP_STRIDED_ROW" && s.Reason.Contains("strided rows"));
        Assert.Contains(res.Skipped, s => s.Name == "MAP_STRIDED_COL" && s.Reason.Contains("strided columns"));
    }

    [Fact]
    public void ResolvesFixNoFncFirstAndImplicitMaxStdAxisAndValidatesAxisPtsFixNoCount()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);
        for (int i = 0; i < 0x40; i++)
            bin[0x100 + i] = (byte)(i + 1);

        const string a2l = """
            /begin PROJECT P ""
              /begin MODULE M ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT C "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT D "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_FixNoFncFirst
                  FIX_NO_AXIS_PTS_X 4
                  FNC_VALUES 1 UBYTE ROW_DIR DIRECT
                  AXIS_PTS_X 2 UBYTE INDEX_INCR DIRECT
                /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_ImplicitMax
                  AXIS_PTS_X 1 UBYTE INDEX_INCR DIRECT
                  FNC_VALUES 2 UBYTE ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_LateNoAxisPts
                  AXIS_PTS_X 1 UBYTE INDEX_INCR DIRECT
                  NO_AXIS_PTS_X 2 UBYTE
                  FNC_VALUES 3 UBYTE ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_Fix8Ax
                  FIX_NO_AXIS_PTS_X 8
                  AXIS_PTS_X 1 UBYTE INDEX_INCR DIRECT
                /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%6.0" "" /end COMPU_METHOD
                /begin AXIS_PTS AX_OVERFLOW "" 0x80000130 rpm RL_Fix8Ax 0 cm_id 4 0 255 /end AXIS_PTS
                /begin CHARACTERISTIC CRV_FIXNO_FNCFIRST "" CURVE 0x80000100 RL_FixNoFncFirst 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 4 0 255 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_IMPLICIT_MAX "" CURVE 0x80000110 RL_ImplicitMax 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 4 0 255 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_LATE_COUNT "" CURVE 0x80000120 RL_LateNoAxisPts 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 4 0 255 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_COM_OVERFLOW "" CURVE 0x80000138 RL_Ub 0 cm_id 0 255
                  /begin AXIS_DESCR COM_AXIS rpm cm_id 4 0 255 AXIS_PTS_REF AX_OVERFLOW /end AXIS_DESCR
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(a2l), bin);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(2, res.Pack!.Maps.Count);
        Assert.Equal(2, res.Skipped.Count);

        MapEntry fixFnc = res.Pack.Maps.Single(m => m.Name == "CRV_FIXNO_FNCFIRST");
        Assert.Equal(0x100, fixFnc.Offset);
        Assert.Equal(0x104, Assert.IsType<DataAxis>(fixFnc.X).Offset);
        Assert.Equal([1.0, 2.0, 3.0, 4.0], fixFnc.TryReadPhysicalValues(bin));

        MapEntry implMax = res.Pack.Maps.Single(m => m.Name == "CRV_IMPLICIT_MAX");
        Assert.Equal(0x110, Assert.IsType<DataAxis>(implMax.X).Offset);
        Assert.Equal(0x114, implMax.Offset);
        Assert.Equal(4, implMax.Cols);

        Assert.Contains(res.Skipped, s => s.Name == "CRV_LATE_COUNT" && s.Reason.Contains("before their count"));
        Assert.Contains(res.Skipped, s => s.Name == "CRV_COM_OVERFLOW" && s.Reason.Contains("AX_OVERFLOW"));
    }

    [Fact]
    public void RawFallbackAxesClearUnitFormatAsIntegersAttachNotesAndCountAsRawShown()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);

        // 0x100: CRV_FORM (STD_AXIS with FORM "X1 * 0.1 - 40", unit "degC")
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x100, 2), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x102, 2), 400);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x104, 2), 800);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x106, 2), 1200);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x108, 2), 10);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x10A, 2), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x10C, 2), 30);

        // 0x120: CRV_QUAD (STD_AXIS with quadratic RAT_FUNC, unit "km/h")
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x120, 2), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x122, 2), 100);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x124, 2), 400);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x126, 2), 900);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x128, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x12A, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x12C, 2), 3);

        // 0x140: CRV_MISSING_TAB (FIX_AXIS with unresolved COMPU_TAB_REF, unit "bar")
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x140, 2), 5);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x142, 2), 6);

        // 0x150: AX_FORM_SHARED (COM_AXIS using FORM) and 0x160: CRV_COM_FORM
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x150, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x152, 2), 500);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x154, 2), 600);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x160, 2), 7);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x162, 2), 8);

        // 0x170: CRV_HYPERBOLIC (STD_AXIS with hyperbolic RAT_FUNC int = p / (0.01*p + 1) => p = int / (1 - 0.01*int))
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x170, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x172, 2), 50); // 50 / 0.5 = 100.0
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x174, 2), 80); // 80 / 0.2 = 400.0
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x176, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x178, 2), 2);

        const string a2l = """
            /begin PROJECT P ""
              /begin MODULE M ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT C "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT D "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Crv
                  NO_AXIS_PTS_X 1 UWORD
                  AXIS_PTS_X 2 UWORD INDEX_INCR DIRECT
                  FNC_VALUES 3 UWORD ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_Ax
                  NO_AXIS_PTS_X 1 UWORD
                  AXIS_PTS_X 2 UWORD INDEX_INCR DIRECT
                /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_Uw FNC_VALUES 1 UWORD ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%6.0" "" /end COMPU_METHOD
                /begin COMPU_METHOD cm_form "" FORM "%6.1" "degC"
                  /begin FORMULA "X1 * 0.1 - 40" /end FORMULA
                /end COMPU_METHOD
                /begin COMPU_METHOD cm_quad "" RAT_FUNC "%6.1" "km/h"
                  COEFFS 1 0 0 0 0 1
                /end COMPU_METHOD
                /begin COMPU_METHOD cm_missing_tab "" TAB_NOINTP "%6.2" "bar"
                  COMPU_TAB_REF does_not_exist
                /end COMPU_METHOD
                /begin COMPU_METHOD cm_hyp "" RAT_FUNC "%6.1" "ms"
                  COEFFS 0 1 0 0 0.01 1
                /end COMPU_METHOD
                /begin AXIS_PTS AX_FORM_SHARED "" 0x80000150 temp RL_Ax 0 cm_form 4 -40 200 /end AXIS_PTS
                /begin CHARACTERISTIC CRV_FORM "" CURVE 0x80000100 RL_Crv 0 cm_id 0 65535
                  /begin AXIS_DESCR STD_AXIS temp cm_form 8 -40 200 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_QUAD "" CURVE 0x80000120 RL_Crv 0 cm_id 0 65535
                  /begin AXIS_DESCR STD_AXIS speed cm_quad 8 0 300 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_MISSING_TAB "" CURVE 0x80000140 RL_Uw 0 cm_id 0 65535
                  /begin AXIS_DESCR FIX_AXIS p cm_missing_tab 2 0 10 FIX_AXIS_PAR_DIST 10 20 2 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_COM_FORM "" CURVE 0x80000160 RL_Uw 0 cm_id 0 65535
                  /begin AXIS_DESCR COM_AXIS temp cm_form 4 -40 200 AXIS_PTS_REF AX_FORM_SHARED /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_HYPERBOLIC "" CURVE 0x80000170 RL_Crv 0 cm_id 0 65535
                  /begin AXIS_DESCR STD_AXIS t cm_hyp 4 0 1000 /end AXIS_DESCR
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(a2l), bin);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(5, res.Pack!.Maps.Count);
        Assert.Equal(4, res.RawShownCount); // CRV_FORM, CRV_QUAD, CRV_MISSING_TAB, CRV_COM_FORM (not CRV_HYPERBOLIC)
        Assert.Contains(res.Notes, n => n.Contains("4 map(s)"));

        MapEntry crvForm = res.Pack.Maps.Single(m => m.Name == "CRV_FORM");
        LabelAxis formX = Assert.IsType<LabelAxis>(crvForm.X);
        Assert.Equal(string.Empty, formX.Unit);
        Assert.Equal(["400", "800", "1200"], formX.Labels);
        Assert.Equal([400.0, 800.0, 1200.0], formX.NumericValues);
        Assert.Contains(crvForm.Notes, n => n.Message.Contains("cm_form") && n.Message.Contains("raw values"));

        MapEntry crvQuad = res.Pack.Maps.Single(m => m.Name == "CRV_QUAD");
        LabelAxis quadX = Assert.IsType<LabelAxis>(crvQuad.X);
        Assert.Equal(string.Empty, quadX.Unit);
        Assert.Equal(["100", "400", "900"], quadX.Labels);
        Assert.Contains(crvQuad.Notes, n => n.Message.Contains("cm_quad") && n.Message.Contains("raw values"));

        MapEntry crvMissing = res.Pack.Maps.Single(m => m.Name == "CRV_MISSING_TAB");
        LabelAxis missX = Assert.IsType<LabelAxis>(crvMissing.X);
        Assert.Equal(string.Empty, missX.Unit);
        Assert.Equal(["10", "30"], missX.Labels);
        Assert.Contains(crvMissing.Notes, n => n.Message.Contains("does_not_exist"));

        MapEntry crvComForm = res.Pack.Maps.Single(m => m.Name == "CRV_COM_FORM");
        LabelAxis comFormX = Assert.IsType<LabelAxis>(crvComForm.X);
        Assert.Equal(string.Empty, comFormX.Unit);
        Assert.Equal(["500", "600"], comFormX.Labels);
        Assert.Contains(crvComForm.Notes, n => n.Message.Contains("cm_form"));

        // Hyperbolic RAT_FUNC evaluates physical values and keeps unit/decimals without marking raw-shown.
        MapEntry crvHyp = res.Pack.Maps.Single(m => m.Name == "CRV_HYPERBOLIC");
        LabelAxis hypX = Assert.IsType<LabelAxis>(crvHyp.X);
        Assert.Equal("ms", hypX.Unit);
        Assert.Equal(["100.0", "400.0"], hypX.Labels);
        Assert.Empty(crvHyp.Notes);

        // XDF export must not tag raw values with the discarded physical unit.
        WriteResult xdf = XdfCodec.Write(res.Pack, new XdfWriteOptions { Title = "RawAxis", BinSize = (uint)bin.Length });
        Assert.True(xdf.IsSuccess, xdf.Error);
        string xdfText = Encoding.UTF8.GetString(xdf.Bytes!);
        Assert.DoesNotContain("<units>degC</units>", xdfText);
        Assert.DoesNotContain("<units>km/h</units>", xdfText);
    }

    [Fact]
    public void TabNoIntpHonorsDefaultValueAndEmptyTableDefaults()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);

        // 0x100: CRV_DEFSTR: X=[0, 1, 99]
        bin[0x100] = 3; bin[0x101] = 0; bin[0x102] = 1; bin[0x103] = 99;
        bin[0x104] = 10; bin[0x105] = 20; bin[0x106] = 30;

        // 0x110: CRV_EMPTY_NUM: X=[5, 6]
        bin[0x110] = 2; bin[0x111] = 5; bin[0x112] = 6;
        bin[0x113] = 10; bin[0x114] = 20;

        // 0x120: CRV_EMPTY_STR: X=[7, 8]
        bin[0x120] = 2; bin[0x121] = 7; bin[0x122] = 8;
        bin[0x123] = 10; bin[0x124] = 20;

        const string a2l = """
            /begin PROJECT P ""
              /begin MODULE M ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT C "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT D "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Crv
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X 2 UBYTE INDEX_INCR DIRECT
                  FNC_VALUES 3 UBYTE ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%6.0" "" /end COMPU_METHOD
                /begin COMPU_METHOD cm_defstr "" TAB_NOINTP "%6.1" "mode" COMPU_TAB_REF tab_defstr /end COMPU_METHOD
                /begin COMPU_TAB tab_defstr "" TAB_NOINTP 2
                  0 10.0
                  1 20.0
                  DEFAULT_VALUE "UNKNOWN"
                /end COMPU_TAB
                /begin COMPU_METHOD cm_empty_num "" TAB_NOINTP "%6.1" "deg" COMPU_TAB_REF tab_empty_num /end COMPU_METHOD
                /begin COMPU_TAB tab_empty_num "" TAB_NOINTP 0
                  DEFAULT_VALUE_NUMERIC 42.0
                /end COMPU_TAB
                /begin COMPU_METHOD cm_empty_str "" TAB_NOINTP "%6.1" "" COMPU_TAB_REF tab_empty_str /end COMPU_METHOD
                /begin COMPU_TAB tab_empty_str "" TAB_NOINTP 0
                  DEFAULT_VALUE "EMPTY"
                /end COMPU_TAB
                /begin CHARACTERISTIC CRV_DEFSTR "" CURVE 0x80000100 RL_Crv 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS m cm_defstr 8 0 255 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_EMPTY_NUM "" CURVE 0x80000110 RL_Crv 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS d cm_empty_num 8 0 255 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_EMPTY_STR "" CURVE 0x80000120 RL_Crv 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS s cm_empty_str 8 0 255 /end AXIS_DESCR
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(a2l), bin);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(0, res.RawShownCount);

        LabelAxis defStrX = Assert.IsType<LabelAxis>(res.Pack!.Maps.Single(m => m.Name == "CRV_DEFSTR").X);
        Assert.Equal(["10.0", "20.0", "UNKNOWN"], defStrX.Labels);
        Assert.Null(defStrX.NumericValues);
        Assert.Equal("mode", defStrX.Unit);

        LabelAxis emptyNumX = Assert.IsType<LabelAxis>(res.Pack.Maps.Single(m => m.Name == "CRV_EMPTY_NUM").X);
        Assert.Equal(["42.0", "42.0"], emptyNumX.Labels);
        Assert.Equal([42.0, 42.0], emptyNumX.NumericValues);
        Assert.Equal("deg", emptyNumX.Unit);

        LabelAxis emptyStrX = Assert.IsType<LabelAxis>(res.Pack.Maps.Single(m => m.Name == "CRV_EMPTY_STR").X);
        Assert.Equal(["EMPTY", "EMPTY"], emptyStrX.Labels);
        Assert.Null(emptyStrX.NumericValues);
    }

    [Fact]
    public void TabIntpInterpolatesUnsortedPairsAndStaysLinearOnLargeTables()
    {
        // Unsorted pairs, duplicates, clamping, and large table perf/allocation check.
        const int tablePairs = 50_000;
        const int axisPts = 4096;

        byte[] bin = new byte[0x2000];
        Encoding.Latin1.GetBytes("INTP").CopyTo(bin, 0x10);

        var sb = new StringBuilder(tablePairs * 14 + 2048);
        sb.Append("""
            /begin PROJECT PerfTest ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "INTP"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal "" DATA FLASH INTERN 0x80000100 0x1F00 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%6.0" "" /end COMPU_METHOD
                /begin COMPU_METHOD cm_unsorted "" TAB_INTP "%6.1" "deg" COMPU_TAB_REF tab_unsorted /end COMPU_METHOD
                /begin COMPU_TAB tab_unsorted "" TAB_INTP 4
                  20 200.0
                  0 0.0
                  10 100.0
                  10 150.0
                /end COMPU_TAB
                /begin COMPU_METHOD cm_big "" TAB_INTP "%6.1" "deg" COMPU_TAB_REF tab_big /end COMPU_METHOD
                /begin COMPU_TAB tab_big "" TAB_INTP 
            """);
        sb.Append(tablePairs).Append('\n');
        for (int i = 0; i < tablePairs; i++)
            sb.Append(i * 2).Append(' ').Append(i * 4).Append('\n');
        sb.Append($$"""
                /end COMPU_TAB
                /begin CHARACTERISTIC CRV_UNSORTED "" CURVE 0x80000100 RL_Ub 0 cm_id 0 255
                  /begin AXIS_DESCR FIX_AXIS x cm_unsorted 5 0 100 /begin FIX_AXIS_PAR_LIST -5 5 10 15 25 /end FIX_AXIS_PAR_LIST /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_BIG "" CURVE 0x80000110 RL_Ub 0 cm_id 0 255
                  /begin AXIS_DESCR FIX_AXIS x cm_big {{axisPts}} 0 200000 FIX_AXIS_PAR_DIST 1 2 {{axisPts}} /end AXIS_DESCR
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """);

        byte[] a2lBytes = Encoding.UTF8.GetBytes(sb.ToString());
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        A2lReadResult res = A2lReader.Read(a2lBytes, bin);
        sw.Stop();
        long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

        Assert.True(res.IsSuccess, res.Error);
        Assert.True(sw.ElapsedMilliseconds < 5000, $"Large TAB_INTP read took {sw.ElapsedMilliseconds} ms");
        Assert.True(allocBytes < 64L * 1024 * 1024, $"Large TAB_INTP allocated {allocBytes / (1024.0 * 1024.0):F1} MB");

        LabelAxis unsortedX = Assert.IsType<LabelAxis>(res.Pack!.Maps.Single(m => m.Name == "CRV_UNSORTED").X);
        Assert.Equal([0.0, 50.0, 100.0, 175.0, 200.0], unsortedX.NumericValues);

        LabelAxis bigX = Assert.IsType<LabelAxis>(res.Pack.Maps.Single(m => m.Name == "CRV_BIG").X);
        Assert.Equal(axisPts, bigX.Count);
        Assert.Equal(2.0, bigX.NumericValues![0], precision: 9);
        Assert.Equal(2.0 * (1 + 2 * (axisPts - 1)), bigX.NumericValues[^1], precision: 9);
    }

    [Fact]
    public void FunctionTreeResolvesCyclesCorrectlyAndStaysLinearOnDeepChains()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("FTREE").CopyTo(bin, 0x10);

        // Part 1: Cycles and tails feeding into cycles produce exact deterministic paths.
        const string cycleA2l = """
            /begin PROJECT P ""
              /begin MODULE M ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "FTREE"
                  /begin MEMORY_SEGMENT C "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT D "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC V_A "" VALUE 0x80000100 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
                /begin CHARACTERISTIC V_B "" VALUE 0x80000101 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
                /begin CHARACTERISTIC V_C "" VALUE 0x80000102 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
                /begin CHARACTERISTIC V_D "" VALUE 0x80000103 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
                /begin CHARACTERISTIC V_P "" VALUE 0x80000104 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
                /begin CHARACTERISTIC V_S "" VALUE 0x80000105 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
                /begin FUNCTION CycA ""
                  /begin SUB_FUNCTION CycB TailC /end SUB_FUNCTION
                  /begin DEF_CHARACTERISTIC V_A /end DEF_CHARACTERISTIC
                /end FUNCTION
                /begin FUNCTION CycB ""
                  /begin SUB_FUNCTION CycA /end SUB_FUNCTION
                  /begin DEF_CHARACTERISTIC V_B /end DEF_CHARACTERISTIC
                /end FUNCTION
                /begin FUNCTION TailC ""
                  /begin SUB_FUNCTION TailD /end SUB_FUNCTION
                  /begin DEF_CHARACTERISTIC V_C /end DEF_CHARACTERISTIC
                /end FUNCTION
                /begin FUNCTION TailD ""
                  /begin DEF_CHARACTERISTIC V_D /end DEF_CHARACTERISTIC
                /end FUNCTION
                /begin FUNCTION Root ""
                  /begin SUB_FUNCTION Mid /end SUB_FUNCTION
                /end FUNCTION
                /begin FUNCTION Mid ""
                  /begin SUB_FUNCTION Leaf1 Leaf2 /end SUB_FUNCTION
                /end FUNCTION
                /begin FUNCTION Leaf1 ""
                  /begin DEF_CHARACTERISTIC V_P /end DEF_CHARACTERISTIC
                /end FUNCTION
                /begin FUNCTION Leaf2 ""
                  /begin DEF_CHARACTERISTIC V_S /end DEF_CHARACTERISTIC
                /end FUNCTION
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult cycRes = A2lReader.Read(Encoding.UTF8.GetBytes(cycleA2l), bin);
        Assert.True(cycRes.IsSuccess, cycRes.Error);
        MapEntry ByName(string n) => cycRes.Pack!.Maps.Single(m => m.Name == n);
        Assert.Equal("CycB/CycA", ByName("V_A").Folder);
        Assert.Equal("CycA/CycB", ByName("V_B").Folder);
        Assert.Equal("CycB/CycA/TailC", ByName("V_C").Folder);
        Assert.Equal("CycB/CycA/TailC/TailD", ByName("V_D").Folder);
        Assert.Equal("Root/Mid/Leaf1", ByName("V_P").Folder);
        Assert.Equal("Root/Mid/Leaf2", ByName("V_S").Folder);

        // Part 2: Deep 8,000-node function chain stays linear in time and memory (both shared-char and deep-leaf cases).
        const int n = 8_000;
        var sb = new StringBuilder(n * 120);
        sb.AppendLine("""
            /begin PROJECT FTree ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "FTREE"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal  "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC VAL0 "" VALUE 0x80000110 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
                /begin CHARACTERISTIC VAL_LEAF "" VALUE 0x80000111 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
            """);
        for (int i = 0; i < n; i++)
        {
            sb.Append($"/begin FUNCTION F{i} \"\" ");
            if (i + 1 < n)
                sb.Append($"/begin SUB_FUNCTION F{i + 1} /end SUB_FUNCTION ");
            if (i == n - 1)
                sb.AppendLine("/begin DEF_CHARACTERISTIC VAL0 VAL_LEAF /end DEF_CHARACTERISTIC /end FUNCTION");
            else
                sb.AppendLine("/begin DEF_CHARACTERISTIC VAL0 /end DEF_CHARACTERISTIC /end FUNCTION");
        }

        sb.AppendLine("  /end MODULE\n/end PROJECT");

        byte[] deepBytes = Encoding.UTF8.GetBytes(sb.ToString());
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        A2lReadResult deepRes = A2lReader.Read(deepBytes, bin);
        sw.Stop();
        long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

        Assert.True(deepRes.IsSuccess, deepRes.Error);
        Assert.Equal("F0", deepRes.Pack!.Maps.Single(m => m.Name == "VAL0").Folder);
        Assert.EndsWith($"/F{n - 2}/F{n - 1}", deepRes.Pack.Maps.Single(m => m.Name == "VAL_LEAF").Folder);
        Assert.True(sw.ElapsedMilliseconds < 5000, $"Deep FunctionTree took {sw.ElapsedMilliseconds} ms");
        Assert.True(allocBytes < 64L * 1024 * 1024, $"Deep FunctionTree allocated {allocBytes / (1024.0 * 1024.0):F1} MB");
    }

    [Fact]
    public void ResolvesSegmentsAndValuesEndingAtTopOf32BitAddressSpace()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("TOP32").CopyTo(bin, 0x10);
        bin[0x110] = 42;
        bin[0x1FE] = 0x34;
        bin[0x1FF] = 0x12;

        const string a2l = """
            /begin PROJECT Top32 ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0xFFFFFE10
                  EPK "TOP32"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0xFFFFFE00 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal  "" DATA FLASH INTERN 0xFFFFFF00 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_Uw FNC_VALUES 1 UWORD ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_UbThenRes FNC_VALUES 1 UBYTE ROW_DIR DIRECT RESERVED 2 UBYTE /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC VAL_HIGH "" VALUE 0xFFFFFF10 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
                /begin CHARACTERISTIC VAL_LAST_U8 "" VALUE 0xFFFFFFFF RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
                /begin CHARACTERISTIC VAL_LAST_U16 "" VALUE 0xFFFFFFFE RL_Uw 0 cm_id 0 65535 /end CHARACTERISTIC
                /begin CHARACTERISTIC VAL_OVERFLOW "" VALUE 0xFFFFFFFF RL_Uw 0 cm_id 0 65535 /end CHARACTERISTIC
                /begin CHARACTERISTIC VAL_TRAILING_OVERFLOW "" VALUE 0xFFFFFFFF RL_UbThenRes 0 cm_id 0 255 /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(a2l), bin);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(0xFFFF_FE00u, res.Layout!.RomBase);
        Assert.Equal(0x1_0000_0000ul, res.Layout.RomEnd);
        Assert.Equal((0xFFFF_FF00u, 0x1_0000_0000ul), res.Layout.CalibrationSegments[0]);
        Assert.Equal(3, res.Pack!.Maps.Count);
        Assert.Equal([42.0], res.Pack.Maps.Single(m => m.Name == "VAL_HIGH").TryReadPhysicalValues(bin));
        Assert.Equal([0x12], res.Pack.Maps.Single(m => m.Name == "VAL_LAST_U8").TryReadPhysicalValues(bin));
        Assert.Equal([0x1234], res.Pack.Maps.Single(m => m.Name == "VAL_LAST_U16").TryReadPhysicalValues(bin));
        Assert.Equal(2, res.Skipped.Count);
        Assert.Contains(res.Skipped, s => s.Name == "VAL_OVERFLOW");
        Assert.Contains(res.Skipped, s => s.Name == "VAL_TRAILING_OVERFLOW");

        // Segment exceeding 0x1_0000_0000 by 1 byte still fails cleanly.
        string tooHighA2l = a2l.Replace("0xFFFFFF00 0x100", "0xFFFFFF00 0x101");
        A2lReadResult tooHigh = A2lReader.Read(Encoding.UTF8.GetBytes(tooHighA2l), new byte[0x201]);
        Assert.False(tooHigh.IsSuccess);
        Assert.Contains("32-bit address space", tooHigh.Error);

        // Segment-less A2L with ManualRomBaseOverride = 0xFFFFFF00 resolves the final byte at 0xFFFFFFFF.
        const string noSegA2l = """
            /begin PROJECT Top32NoSeg ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC VAL_MID  "" VALUE 0xFFFFFF10 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
                /begin CHARACTERISTIC VAL_LAST "" VALUE 0xFFFFFFFF RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        byte[] bin256 = new byte[0x100];
        bin256[0x10] = 42;
        bin256[0xFF] = 99;
        A2lReadResult resB = A2lReader.Read(
            Encoding.UTF8.GetBytes(noSegA2l),
            bin256,
            new A2lOptions(A2lBinMatch.Relaxed, ManualRomBaseOverride: 0xFFFF_FF00));
        Assert.True(resB.IsSuccess, resB.Error);
        Assert.Equal(0x1_0000_0000ul, resB.Layout!.RomEnd);
        Assert.Equal(2, resB.Pack!.Maps.Count);
        Assert.Empty(resB.Skipped);
        Assert.Equal([99.0], resB.Pack.Maps.Single(m => m.Name == "VAL_LAST").TryReadPhysicalValues(bin256));
    }

    [Fact]
    public void IgnoresZeroSizeMemorySegmentsRegardlessOfOrder()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("ZSEG").CopyTo(bin, 0x10);
        bin[0x110] = 77;

        static string MakeA2l(string segBlock) => $$"""
            /begin PROJECT ZSeg ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "ZSEG"
                  {{segBlock}}
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC VAL0 "" VALUE 0x80000110 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        const string order1 = """
            /begin MEMORY_SEGMENT Code  "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
            /begin MEMORY_SEGMENT Empty "" CODE FLASH INTERN 0x80000000 0x0   -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
            /begin MEMORY_SEGMENT Cal   "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
            """;
        const string order2 = """
            /begin MEMORY_SEGMENT Empty "" CODE FLASH INTERN 0x80000000 0x0   -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
            /begin MEMORY_SEGMENT Code  "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
            /begin MEMORY_SEGMENT Cal   "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
            """;
        const string withStubAtZero = """
            /begin MEMORY_SEGMENT Stub "" CODE FLASH INTERN 0x0        0x0   -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
            /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
            /begin MEMORY_SEGMENT Cal  "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
            """;

        foreach (string segs in new[] { order1, order2, withStubAtZero })
        {
            A2lReadResult rStrict = A2lReader.Read(Encoding.UTF8.GetBytes(MakeA2l(segs)), bin);
            Assert.True(rStrict.IsSuccess, rStrict.Error);
            Assert.Equal(0x8000_0000u, rStrict.Layout!.RomBase);
            Assert.Equal(0x8000_0200ul, rStrict.Layout.RomEnd);
            Assert.Single(rStrict.Pack!.Maps);
            Assert.Equal([77.0], rStrict.Pack.Maps[0].TryReadPhysicalValues(bin));
        }

        A2lReadResult rRelaxed = A2lReader.Read(
            Encoding.UTF8.GetBytes(MakeA2l(withStubAtZero)),
            bin,
            new A2lOptions(A2lBinMatch.Relaxed));
        Assert.True(rRelaxed.IsSuccess, rRelaxed.Error);
        Assert.Equal(0x8000_0000u, rRelaxed.Layout!.RomBase);
        Assert.Single(rRelaxed.Pack!.Maps);
    }

    [Fact]
    public void HandlesCalibrationVariablesAndExcludeFromFlashPrgTypes()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("ASAP2").CopyTo(bin, 0x10);
        bin[0x110] = 55;

        const string calVarAndExclA2l = """
            /begin PROJECT CalVar ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "ASAP2"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal  "" CALIBRATION_VARIABLES FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Otp  "" EXCLUDE_FROM_FLASH FLASH INTERN 0xAF000000 0x1000 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC VAL_CAL "" VALUE 0x80000110 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult strictRes = A2lReader.Read(Encoding.UTF8.GetBytes(calVarAndExclA2l), bin);
        Assert.True(strictRes.IsSuccess, strictRes.Error);
        Assert.Equal(0x8000_0000u, strictRes.Layout!.RomBase);
        Assert.Equal(0x8000_0200ul, strictRes.Layout.RomEnd);
        Assert.Single(strictRes.Layout.CalibrationSegments);
        Assert.Equal((0x8000_0100u, 0x8000_0200ul), strictRes.Layout.CalibrationSegments[0]);
        Assert.Single(strictRes.Pack!.Maps);
        Assert.Equal([55.0], strictRes.Pack.Maps[0].TryReadPhysicalValues(bin));

        // EPROM fallback also ignores EXCLUDE_FROM_FLASH and zero-size FLASH segments.
        const string epromFallbackA2l = """
            /begin PROJECT EpromExcl ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "ASAP2"
                  /begin MEMORY_SEGMENT IgnoredFlash "" EXCLUDE_FROM_FLASH FLASH INTERN 0xAF000000 0x1000 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Code "" CODE EPROM INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal  "" CALIBRATION_VARIABLES EPROM INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Otp  "" EXCLUDE_FROM_FLASH EPROM INTERN 0xAF001000 0x1000 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC VAL_CAL "" VALUE 0x80000110 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult epromRes = A2lReader.Read(Encoding.UTF8.GetBytes(epromFallbackA2l), bin);
        Assert.True(epromRes.IsSuccess, epromRes.Error);
        Assert.Single(epromRes.Pack!.Maps);
    }

    [Fact]
    public void MatchesWindows1252EpkBytesInStrictMode()
    {
        Encoding cp1252 = Encoding.GetEncoding(1252);
        byte[] epkRawBytes = cp1252.GetBytes("TEST–EPK"); // 0x96 = en-dash in CP-1252

        byte[] bin = new byte[0x200];
        epkRawBytes.CopyTo(bin, 0x10);
        bin[0x110] = 123;

        const string a2lText = """
            /begin PROJECT Cp1252Epk ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "TEST–EPK"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal  "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC VAL0 "" VALUE 0x80000110 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult ok = A2lReader.Read(cp1252.GetBytes(a2lText), bin);
        Assert.True(ok.IsSuccess, ok.Error);
        Assert.Equal("TEST–EPK", ok.Layout!.Epk);
        Assert.Single(ok.Pack!.Maps);

        // Wrong byte at the CP-1252 position still fails Strict EPK matching.
        byte[] wrongBin = (byte[])bin.Clone();
        wrongBin[0x14] = (byte)'-';
        A2lReadResult mismatch = A2lReader.Read(cp1252.GetBytes(a2lText), wrongBin);
        Assert.False(mismatch.IsSuccess);

        // Character unrepresentable in CP-1252 must not falsely match '?' in the BIN.
        byte[] questionBin = new byte[0x200];
        Encoding.ASCII.GetBytes("TEST?EPK").CopyTo(questionBin, 0x10);
        string nonCp1252A2l = a2lText.Replace("TEST–EPK", "TESTαEPK");
        A2lReadResult unrepresentable = A2lReader.Read(Encoding.UTF8.GetBytes(nonCp1252A2l), questionBin);
        Assert.False(unrepresentable.IsSuccess);
    }

    [Fact]
    public void CoalescesAdjacentCalibrationSegmentsForAllowedAreaChecks()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("ADJ").CopyTo(bin, 0x10);
        bin[0x17E] = 1;
        bin[0x17F] = 2;
        bin[0x180] = 3;
        bin[0x181] = 4;

        const string adjacentA2l = """
            /begin PROJECT AdjSeg ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "ADJ"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal0 "" DATA FLASH INTERN 0x80000100 0x80  -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal1 "" DATA FLASH INTERN 0x80000180 0x80  -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC BLK_SPAN "" VAL_BLK 0x8000017E RL_Ub 0 cm_id 0 255 NUMBER 4 /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(adjacentA2l), bin);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Single(res.Pack!.Maps);
        Assert.Empty(res.Skipped);
        Assert.Equal([1.0, 2.0, 3.0, 4.0], res.Pack.Maps[0].TryReadPhysicalValues(bin));

        // Non-abutting segments with a gap must still reject a block spanning the gap.
        const string gappedA2l = """
            /begin PROJECT GapSeg ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "ADJ"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal0 "" DATA FLASH INTERN 0x80000100 0x7F  -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal1 "" DATA FLASH INTERN 0x80000180 0x80  -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC BLK_SPAN "" VAL_BLK 0x8000017E RL_Ub 0 cm_id 0 255 NUMBER 4 /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult gapRes = A2lReader.Read(Encoding.UTF8.GetBytes(gappedA2l), bin);
        Assert.True(gapRes.IsSuccess, gapRes.Error);
        Assert.Empty(gapRes.Pack!.Maps);
        Assert.Single(gapRes.Skipped);
        Assert.Contains("outside the calibration area", gapRes.Skipped[0].Reason);
    }

    [Fact]
    public void ComAxisUsesReferencedAxisPtsMaxAxisPointsForStaticLayout()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);

        // AX_MAX4 at 0x100: count=2, MaxAxisPoints=4
        bin[0x100] = 2;
        bin[0x101] = 10;
        bin[0x102] = 20;

        // AX_MAX2 at 0x110: count=2, MaxAxisPoints=2
        bin[0x110] = 2;
        bin[0x111] = 30;
        bin[0x112] = 40;

        // MAP_CONTIG_COM values at 0x130: 2x2 contiguous
        bin[0x130] = 1;
        bin[0x131] = 2;
        bin[0x132] = 3;
        bin[0x133] = 4;

        // MAP_SAO_TRAILING_Y at 0x140: FNC_VALUES reserves maxCols(4)*maxRows(2) = 8 bytes -> Y axis at 0x148
        bin[0x140] = 11;
        bin[0x141] = 12;
        bin[0x142] = 13;
        bin[0x143] = 14;
        bin[0x148] = 50;
        bin[0x149] = 60;

        const string a2l = """
            /begin PROJECT ComMax ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal  "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ax
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X    2 UBYTE INDEX_INCR DIRECT
                /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_StaticRow
                  STATIC_RECORD_LAYOUT
                  FNC_VALUES 1 UBYTE ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_SaoTrailingY
                  STATIC_ADDRESS_OFFSETS
                  FNC_VALUES 1 UBYTE ROW_DIR DIRECT
                  AXIS_PTS_Y 2 UBYTE INDEX_INCR DIRECT
                /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin AXIS_PTS AX_MAX4 "" 0x80000100 rpm RL_Ax 0 cm_id 4 0 255 /end AXIS_PTS
                /begin AXIS_PTS AX_MAX2 "" 0x80000110 rpm RL_Ax 0 cm_id 2 0 255 /end AXIS_PTS
                /begin CHARACTERISTIC MAP_STRIDED_COM "" MAP 0x80000120 RL_StaticRow 0 cm_id 0 255
                  /begin AXIS_DESCR COM_AXIS rpm cm_id 2 0 255 AXIS_PTS_REF AX_MAX4 /end AXIS_DESCR
                  /begin AXIS_DESCR FIX_AXIS load cm_id 2 0 100 FIX_AXIS_PAR_DIST 10 10 2 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC MAP_CONTIG_COM "" MAP 0x80000130 RL_StaticRow 0 cm_id 0 255
                  /begin AXIS_DESCR COM_AXIS rpm cm_id 4 0 255 AXIS_PTS_REF AX_MAX2 /end AXIS_DESCR
                  /begin AXIS_DESCR FIX_AXIS load cm_id 2 0 100 FIX_AXIS_PAR_DIST 10 10 2 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC MAP_SAO_TRAILING_Y "" MAP 0x80000140 RL_SaoTrailingY 0 cm_id 0 255
                  /begin AXIS_DESCR COM_AXIS rpm cm_id 2 0 255 AXIS_PTS_REF AX_MAX4 /end AXIS_DESCR
                  /begin AXIS_DESCR STD_AXIS load cm_id 2 0 100 /end AXIS_DESCR
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(a2l), bin);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(2, res.Pack!.Maps.Count);
        Assert.Single(res.Skipped);
        Assert.Contains(res.Skipped, s => s.Name == "MAP_STRIDED_COM" && s.Reason.Contains("strided rows"));

        MapEntry contig = res.Pack.Maps.Single(m => m.Name == "MAP_CONTIG_COM");
        Assert.Equal([1.0, 2.0, 3.0, 4.0], contig.TryReadPhysicalValues(bin));

        MapEntry trailingY = res.Pack.Maps.Single(m => m.Name == "MAP_SAO_TRAILING_Y");
        Assert.Equal(0x140, trailingY.Offset);
        DataAxis yAxis = Assert.IsType<DataAxis>(trailingY.Y);
        Assert.Equal(0x148, yAxis.Offset);
        Assert.Equal(2, yAxis.Count);
    }

    [Fact]
    public void RejectsSharedAxisPtsAndInlineStdAxisOutsideAllowedArea()
    {
        // Layout: Code1 [0x00..0x80), Gap [0x80..0xA0), Code2 [0xA0..0x100), Cal [0x100..0x200)
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);

        // AX_CODE at 0x40 (inside Code1)
        bin[0x40] = 2; bin[0x41] = 10; bin[0x42] = 20;

        // AX_GAP_PTS at 0x7E (count in Code1, 2 pts span 0x7F..0x81 into unmapped gap)
        bin[0x7E] = 2; bin[0x7F] = 10; bin[0x80] = 20;

        // CRV_STD_GAP_PTS at 0x9D (count at 0x9D & pts 0x9E..0x9F in gap, values 0xA0..0xA1 in Code2)
        // AX_GAP_COUNT at 0x9F (count at 0x9F in gap, pts 0xA0..0xA1 in Code2)
        bin[0x9D] = 2; bin[0x9E] = 1; bin[0x9F] = 2; bin[0xA0] = 10; bin[0xA1] = 20;

        // CRV_STD_CODE_PTS at 0xFD (count 0xFD & pts 0xFE..0xFF in Code2, values 0x100..0x101 in Cal)
        // CRV_STD_CODE_COUNT at 0xFF (count 0xFF in Code2, pts 0x100..0x101 in Cal, values 0x102..0x103 in Cal)
        bin[0xFD] = 2; bin[0xFE] = 1; bin[0xFF] = 2;
        bin[0x100] = 5; bin[0x101] = 6; bin[0x102] = 7; bin[0x103] = 8;

        // Values in Cal for COM_AXIS curves
        bin[0x110] = 1; bin[0x111] = 2;
        bin[0x114] = 1; bin[0x115] = 2;
        bin[0x118] = 1; bin[0x119] = 2;
        bin[0x11C] = 1; bin[0x11D] = 2;

        const string a2l = """
            /begin PROJECT AxisArea ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT Code1 "" CODE FLASH INTERN 0x80000000 0x80  -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Code2 "" CODE FLASH INTERN 0x800000A0 0x60  -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal   "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_Ax
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X    2 UBYTE INDEX_INCR DIRECT
                /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_CrvStd
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X    2 UBYTE INDEX_INCR DIRECT
                  FNC_VALUES    3 UBYTE ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin AXIS_PTS AX_CODE      "" 0x80000040 rpm RL_Ax 0 cm_id 4 0 255 /end AXIS_PTS
                /begin AXIS_PTS AX_GAP_PTS   "" 0x8000007E rpm RL_Ax 0 cm_id 4 0 255 /end AXIS_PTS
                /begin AXIS_PTS AX_GAP_COUNT "" 0x8000009F rpm RL_Ax 0 cm_id 4 0 255 /end AXIS_PTS
                /begin AXIS_PTS AX_RAM       "" 0x70000000 rpm RL_Ax 0 cm_id 4 0 255 /end AXIS_PTS
                /begin CHARACTERISTIC CRV_COM_CODE "" CURVE 0x80000110 RL_Ub 0 cm_id 0 255
                  /begin AXIS_DESCR COM_AXIS rpm cm_id 4 0 255 AXIS_PTS_REF AX_CODE /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_COM_GAP_PTS "" CURVE 0x80000114 RL_Ub 0 cm_id 0 255
                  /begin AXIS_DESCR COM_AXIS rpm cm_id 4 0 255 AXIS_PTS_REF AX_GAP_PTS /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_COM_GAP_COUNT "" CURVE 0x80000118 RL_Ub 0 cm_id 0 255
                  /begin AXIS_DESCR COM_AXIS rpm cm_id 4 0 255 AXIS_PTS_REF AX_GAP_COUNT /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_COM_RAM "" CURVE 0x8000011C RL_Ub 0 cm_id 0 255
                  /begin AXIS_DESCR COM_AXIS rpm cm_id 4 0 255 AXIS_PTS_REF AX_RAM /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_STD_CODE_PTS "" CURVE 0x800000FD RL_CrvStd 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 4 0 255 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_STD_CODE_COUNT "" CURVE 0x800000FF RL_CrvStd 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 4 0 255 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_STD_GAP_PTS "" CURVE 0x8000009D RL_CrvStd 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 4 0 255 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_STD_RAM "" CURVE 0x70000000 RL_CrvStd 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS rpm cm_id 4 0 255 /end AXIS_DESCR
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        byte[] a2lBytes = Encoding.UTF8.GetBytes(a2l);

        // Calibration-only mode rejects every CODE, gap, and RAM axis.
        A2lReadResult calOnly = A2lReader.Read(a2lBytes, bin);
        Assert.True(calOnly.IsSuccess, calOnly.Error);
        Assert.Empty(calOnly.Pack!.Maps);
        Assert.Equal(8, calOnly.Skipped.Count);
        Assert.Contains(calOnly.Skipped, s => s.Name == "CRV_STD_CODE_PTS" && s.Reason.Contains("outside the calibration area"));
        Assert.Contains(calOnly.Skipped, s => s.Name == "CRV_STD_CODE_COUNT" && s.Reason.Contains("outside the calibration area"));
        Assert.Contains(calOnly.Skipped, s => s.Name == "CRV_STD_GAP_PTS" && s.Reason.Contains("outside the calibration area"));

        // IncludeNonCalibrationFlash accepts CODE axes but still rejects RAM and unmapped FLASH gaps.
        A2lReadResult allFlash = A2lReader.Read(a2lBytes, bin, new A2lOptions(IncludeNonCalibrationFlash: true));
        Assert.True(allFlash.IsSuccess, allFlash.Error);
        Assert.Equal(
            ["CRV_COM_CODE", "CRV_STD_CODE_PTS", "CRV_STD_CODE_COUNT"],
            allFlash.Pack!.Maps.Select(m => m.Name).ToArray());
        Assert.Equal(5, allFlash.Skipped.Count);
        Assert.Contains(allFlash.Skipped, s => s.Name == "CRV_COM_GAP_PTS");
        Assert.Contains(allFlash.Skipped, s => s.Name == "CRV_COM_GAP_COUNT");
        Assert.Contains(allFlash.Skipped, s => s.Name == "CRV_COM_RAM");
        Assert.Contains(allFlash.Skipped, s => s.Name == "CRV_STD_GAP_PTS" && s.Reason.Contains("outside the calibration area"));
        Assert.Contains(allFlash.Skipped, s => s.Name == "CRV_STD_RAM");
    }

    [Fact]
    public void ComAxisHonorsAxisDescrConversionFormatAndPhysUnitOverrides()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);

        // AX_NO_COMPU at 0x100: count=3, [10, 20, 30]
        bin[0x100] = 3; bin[0x101] = 10; bin[0x102] = 20; bin[0x103] = 30;
        // AX_WITH_COMPU at 0x110: count=2, [100, 200]
        bin[0x110] = 2; bin[0x111] = 100; bin[0x112] = 200;

        const string a2l = """
            /begin PROJECT ComOverride ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal  "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_Ax
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X    2 UBYTE INDEX_INCR DIRECT
                /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id    "" IDENTICAL "%4.0" ""     /end COMPU_METHOD
                /begin COMPU_METHOD cm_scale "" LINEAR    "%6.1" "bar"  COEFFS_LINEAR 0.5  0.0 /end COMPU_METHOD
                /begin COMPU_METHOD cm_orig  "" LINEAR    "%6.0" "rpm"  COEFFS_LINEAR 1.0  0.0 /end COMPU_METHOD
                /begin COMPU_METHOD cm_alt   "" LINEAR    "%6.2" "krpm" COEFFS_LINEAR 0.01 0.0 /end COMPU_METHOD
                /begin AXIS_PTS AX_NO_COMPU   "" 0x80000100 press RL_Ax 0 NO_COMPU_METHOD 4 0 255 /end AXIS_PTS
                /begin AXIS_PTS AX_WITH_COMPU "" 0x80000110 rpm   RL_Ax 0 cm_orig         4 0 255 /end AXIS_PTS
                /begin CHARACTERISTIC CRV_FROM_NOCOMPU "" CURVE 0x80000120 RL_Ub 0 cm_id 0 255
                  /begin AXIS_DESCR COM_AXIS press cm_scale 4 0 100
                    AXIS_PTS_REF AX_NO_COMPU
                    FORMAT "%6.3"
                    PHYS_UNIT "MPa"
                  /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_OVERRIDE_COMPU "" CURVE 0x80000130 RL_Ub 0 cm_id 0 255
                  /begin AXIS_DESCR COM_AXIS rpm cm_alt 4 0 10
                    AXIS_PTS_REF AX_WITH_COMPU
                    FORMAT "%6.4"
                    PHYS_UNIT "kRPM"
                  /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_OVERRIDE_FMT_UNIT "" CURVE 0x80000140 RL_Ub 0 cm_id 0 255
                  /begin AXIS_DESCR COM_AXIS rpm NO_COMPU_METHOD 4 0 1000
                    AXIS_PTS_REF AX_WITH_COMPU
                    FORMAT "%6.2"
                    PHYS_UNIT "1/min"
                  /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_INHERIT_DEFAULTS "" CURVE 0x80000150 RL_Ub 0 cm_id 0 255
                  /begin AXIS_DESCR COM_AXIS rpm NO_COMPU_METHOD 4 0 1000
                    AXIS_PTS_REF AX_WITH_COMPU
                  /end AXIS_DESCR
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(a2l), bin);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(4, res.Pack!.Maps.Count);

        DataAxis fromNoCompu = Assert.IsType<DataAxis>(res.Pack.Maps.Single(m => m.Name == "CRV_FROM_NOCOMPU").X);
        Assert.True(fromNoCompu.IsShared);
        Assert.Equal(0x101, fromNoCompu.Offset);
        Assert.Equal(new LinearScale(0.5, 0.0), fromNoCompu.Scale);
        Assert.Equal(3, fromNoCompu.Decimals);
        Assert.Equal("MPa", fromNoCompu.Unit);

        DataAxis overrideCompu = Assert.IsType<DataAxis>(res.Pack.Maps.Single(m => m.Name == "CRV_OVERRIDE_COMPU").X);
        Assert.True(overrideCompu.IsShared);
        Assert.Equal(0x111, overrideCompu.Offset);
        Assert.Equal(new LinearScale(0.01, 0.0), overrideCompu.Scale);
        Assert.Equal(4, overrideCompu.Decimals);
        Assert.Equal("kRPM", overrideCompu.Unit);

        DataAxis overrideFmtUnit = Assert.IsType<DataAxis>(res.Pack.Maps.Single(m => m.Name == "CRV_OVERRIDE_FMT_UNIT").X);
        Assert.True(overrideFmtUnit.IsShared);
        Assert.Equal(new LinearScale(1.0, 0.0), overrideFmtUnit.Scale);
        Assert.Equal(2, overrideFmtUnit.Decimals);
        Assert.Equal("1/min", overrideFmtUnit.Unit);

        DataAxis inheritDefaults = Assert.IsType<DataAxis>(res.Pack.Maps.Single(m => m.Name == "CRV_INHERIT_DEFAULTS").X);
        Assert.True(inheritDefaults.IsShared);
        Assert.Equal(new LinearScale(1.0, 0.0), inheritDefaults.Scale);
        Assert.Equal(0, inheritDefaults.Decimals);
        Assert.Equal("rpm", inheritDefaults.Unit);
    }

    [Fact]
    public void ValBlkMatrixDimPreserves2DShapeAccepts65x65AndSkips3D()
    {
        byte[] bin = new byte[0x2000];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);
        for (int i = 0; i < 12; i++)
        {
            bin[0x100 + i] = (byte)(i + 1);
            bin[0x110 + i] = (byte)(i + 1);
        }

        const string a2l = """
            /begin PROJECT MatrixBlk ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100  -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal  "" DATA FLASH INTERN 0x80000100 0x1F00 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_UbRow FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_UbCol FNC_VALUES 1 UBYTE COLUMN_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC BLK_2D_COL "" VAL_BLK 0x80000100 RL_UbCol 0 cm_id 0 255
                  NUMBER 12
                  MATRIX_DIM 4 3 1
                /end CHARACTERISTIC
                /begin CHARACTERISTIC BLK_2D_ROW "" VAL_BLK 0x80000110 RL_UbRow 0 cm_id 0 255
                  MATRIX_DIM 4 3 1
                /end CHARACTERISTIC
                /begin CHARACTERISTIC BLK_1D_TRAIL1 "" VAL_BLK 0x80000120 RL_UbRow 0 cm_id 0 255
                  MATRIX_DIM 4 1 1
                /end CHARACTERISTIC
                /begin CHARACTERISTIC BLK_65X65 "" VAL_BLK 0x80000200 RL_UbRow 0 cm_id 0 255
                  MATRIX_DIM 65 65 1
                /end CHARACTERISTIC
                /begin CHARACTERISTIC BLK_3D "" VAL_BLK 0x80000130 RL_UbRow 0 cm_id 0 255
                  MATRIX_DIM 2 3 2
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(a2l), bin);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(4, res.Pack!.Maps.Count);
        Assert.Single(res.Skipped);
        Assert.Contains(res.Skipped, s => s.Name == "BLK_3D" && s.Reason.Contains("more than 2 dimensions"));

        MapEntry col2d = res.Pack.Maps.Single(m => m.Name == "BLK_2D_COL");
        Assert.Equal(Shape.Map, col2d.Shape);
        Assert.Equal(3, col2d.Rows);
        Assert.Equal(4, col2d.Cols);
        Assert.True(col2d.ColumnMajor);
        Assert.Equal(4, Assert.IsType<IndexAxis>(col2d.X).Count);
        Assert.Equal(3, Assert.IsType<IndexAxis>(col2d.Y).Count);

        MapEntry row2d = res.Pack.Maps.Single(m => m.Name == "BLK_2D_ROW");
        Assert.Equal(Shape.Map, row2d.Shape);
        Assert.Equal(3, row2d.Rows);
        Assert.Equal(4, row2d.Cols);
        Assert.False(row2d.ColumnMajor);

        MapEntry blk1d = res.Pack.Maps.Single(m => m.Name == "BLK_1D_TRAIL1");
        Assert.Equal(Shape.Curve, blk1d.Shape);
        Assert.Equal(1, blk1d.Rows);
        Assert.Equal(4, blk1d.Cols);

        MapEntry blk65 = res.Pack.Maps.Single(m => m.Name == "BLK_65X65");
        Assert.Equal(Shape.Map, blk65.Shape);
        Assert.Equal(65, blk65.Rows);
        Assert.Equal(65, blk65.Cols);
    }

    [Fact]
    public void RawShownFloat32PreservesDecimalsAndRejectsFloatBitMask()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(0x100, 4), 1.2345f);
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(0x104, 4), 2.5f);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(0x108, 2), 42);
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(0x10C, 4), 3.0f);
        BinaryPrimitives.WriteUInt32LittleEndian(bin.AsSpan(0x110, 4), 0x12345678u);

        const string a2l = """
            /begin PROJECT FltRawMask ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal  "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_F32 FNC_VALUES 1 FLOAT32_IEEE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_U16 FNC_VALUES 1 UWORD ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_U32 FNC_VALUES 1 ULONG ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%6.2" "" /end COMPU_METHOD
                /begin COMPU_METHOD cm_form "" FORM "%6.4" "ms"
                  /begin FORMULA "X1 * X1" /end FORMULA
                /end COMPU_METHOD
                /begin CHARACTERISTIC FLT_RAW_FORM "" VALUE 0x80000100 RL_F32 0 cm_form -100 100 /end CHARACTERISTIC
                /begin CHARACTERISTIC FLT_RAW_FMT_OV "" VALUE 0x80000104 RL_F32 0 cm_form -100 100
                  FORMAT "%8.5"
                /end CHARACTERISTIC
                /begin CHARACTERISTIC U16_RAW_FORM "" VALUE 0x80000108 RL_U16 0 cm_form 0 65535 /end CHARACTERISTIC
                /begin CHARACTERISTIC FLT_BITMASK "" VALUE 0x8000010C RL_F32 0 cm_id -100 100
                  BIT_MASK 0xFFFFFFFF
                /end CHARACTERISTIC
                /begin CHARACTERISTIC U32_FULLMASK "" VALUE 0x80000110 RL_U32 0 cm_id 0 4294967295
                  BIT_MASK 0xFFFFFFFF
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(a2l), bin);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(4, res.Pack!.Maps.Count);
        Assert.Equal(3, res.RawShownCount);
        Assert.Single(res.Skipped);
        Assert.Contains(res.Skipped, s => s.Name == "FLT_BITMASK" && s.Reason.Contains("bitfield"));

        MapEntry fltRaw = res.Pack.Maps.Single(m => m.Name == "FLT_RAW_FORM");
        Assert.Equal(LinearScale.Identity, fltRaw.Scale);
        Assert.Equal(string.Empty, fltRaw.Unit);
        Assert.Equal(4, fltRaw.Decimals);

        MapEntry fltOv = res.Pack.Maps.Single(m => m.Name == "FLT_RAW_FMT_OV");
        Assert.Equal(5, fltOv.Decimals);

        MapEntry u16Raw = res.Pack.Maps.Single(m => m.Name == "U16_RAW_FORM");
        Assert.Equal(0, u16Raw.Decimals);

        Assert.Contains(res.Pack.Maps, m => m.Name == "U32_FULLMASK");
    }

    [Fact]
    public void NormalizesNoInputQuantitySentinelAcrossAxisKinds()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);
        bin[0x100] = 2; bin[0x101] = 10; bin[0x102] = 20;
        bin[0x110] = 2; bin[0x111] = 30; bin[0x112] = 40;
        bin[0x140] = 2; bin[0x141] = 1; bin[0x142] = 2; bin[0x143] = 5; bin[0x144] = 6;

        const string a2l = """
            /begin PROJECT NoIq ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal  "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_Ax
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X    2 UBYTE INDEX_INCR DIRECT
                /end RECORD_LAYOUT
                /begin RECORD_LAYOUT RL_CrvStd
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X    2 UBYTE INDEX_INCR DIRECT
                  FNC_VALUES    3 UBYTE ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin AXIS_PTS AX_RPM   "" 0x80000100 rpm               RL_Ax 0 cm_id 4 0 255 /end AXIS_PTS
                /begin AXIS_PTS AX_NO_IQ "" 0x80000110 NO_INPUT_QUANTITY RL_Ax 0 cm_id 4 0 255 /end AXIS_PTS
                /begin CHARACTERISTIC CRV_COM_FALLBACK "" CURVE 0x80000120 RL_Ub 0 cm_id 0 255
                  /begin AXIS_DESCR COM_AXIS NO_INPUT_QUANTITY cm_id 4 0 255 AXIS_PTS_REF AX_RPM /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_COM_EMPTY "" CURVE 0x80000130 RL_Ub 0 cm_id 0 255
                  /begin AXIS_DESCR COM_AXIS NO_INPUT_QUANTITY cm_id 4 0 255 AXIS_PTS_REF AX_NO_IQ /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_STD_EMPTY "" CURVE 0x80000140 RL_CrvStd 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS NO_INPUT_QUANTITY cm_id 4 0 255 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_FIX_EMPTY "" CURVE 0x80000150 RL_Ub 0 cm_id 0 255
                  /begin AXIS_DESCR FIX_AXIS NO_INPUT_QUANTITY cm_id 2 0 10 FIX_AXIS_PAR_DIST 0 1 2 /end AXIS_DESCR
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(a2l), bin);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal("rpm", res.Pack!.Maps.Single(m => m.Name == "CRV_COM_FALLBACK").X!.Name);
        Assert.Equal(string.Empty, res.Pack.Maps.Single(m => m.Name == "CRV_COM_EMPTY").X!.Name);
        Assert.Equal(string.Empty, res.Pack.Maps.Single(m => m.Name == "CRV_STD_EMPTY").X!.Name);
        Assert.Equal(string.Empty, res.Pack.Maps.Single(m => m.Name == "CRV_FIX_EMPTY").X!.Name);
    }

    [Fact]
    public void TabNoIntpPartialMissFormatsAllAxisPointsAsRaw()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);

        // CRV_PARTIAL_MISS: X=[0, 1, 99] (0 and 1 hit table, 99 misses with no default)
        bin[0x100] = 3; bin[0x101] = 0; bin[0x102] = 1; bin[0x103] = 99;
        bin[0x104] = 1; bin[0x105] = 2; bin[0x106] = 3;

        // CRV_ALL_HIT: X=[0, 1] (all points hit table)
        bin[0x110] = 2; bin[0x111] = 0; bin[0x112] = 1;
        bin[0x113] = 4; bin[0x114] = 5;

        const string a2l = """
            /begin PROJECT PartialTab ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal  "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Crv
                  NO_AXIS_PTS_X 1 UBYTE
                  AXIS_PTS_X    2 UBYTE INDEX_INCR DIRECT
                  FNC_VALUES    3 UBYTE ROW_DIR DIRECT
                /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin COMPU_METHOD cm_partial "" TAB_NOINTP "%6.1" "deg" COMPU_TAB_REF tab_partial /end COMPU_METHOD
                /begin COMPU_TAB tab_partial "" TAB_NOINTP 2
                  0 10.0
                  1 20.0
                /end COMPU_TAB
                /begin CHARACTERISTIC CRV_PARTIAL_MISS "" CURVE 0x80000100 RL_Crv 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS mode cm_partial 8 0 255 /end AXIS_DESCR
                /end CHARACTERISTIC
                /begin CHARACTERISTIC CRV_ALL_HIT "" CURVE 0x80000110 RL_Crv 0 cm_id 0 255
                  /begin AXIS_DESCR STD_AXIS mode cm_partial 8 0 255 /end AXIS_DESCR
                /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(a2l), bin);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(1, res.RawShownCount);

        LabelAxis missX = Assert.IsType<LabelAxis>(res.Pack!.Maps.Single(m => m.Name == "CRV_PARTIAL_MISS").X);
        Assert.Equal(string.Empty, missX.Unit);
        Assert.Equal(["0", "1", "99"], missX.Labels);
        Assert.Equal([0.0, 1.0, 99.0], missX.NumericValues);

        LabelAxis hitX = Assert.IsType<LabelAxis>(res.Pack.Maps.Single(m => m.Name == "CRV_ALL_HIT").X);
        Assert.Equal("deg", hitX.Unit);
        Assert.Equal(["10.0", "20.0"], hitX.Labels);
        Assert.Equal([10.0, 20.0], hitX.NumericValues);
    }

    [Fact]
    public void MapEntryIndexMatchesSourceCharacteristicIndexAfterSkips()
    {
        byte[] bin = new byte[0x200];
        Encoding.Latin1.GetBytes("EPK1").CopyTo(bin, 0x10);
        bin[0x110] = 11;
        bin[0x120] = 22;

        const string a2l = """
            /begin PROJECT SourceIdx ""
              /begin MODULE ECU ""
                /begin MOD_COMMON "" BYTE_ORDER MSB_LAST /end MOD_COMMON
                /begin MOD_PAR ""
                  ADDR_EPK 0x80000010
                  EPK "EPK1"
                  /begin MEMORY_SEGMENT Code "" CODE FLASH INTERN 0x80000000 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                  /begin MEMORY_SEGMENT Cal  "" DATA FLASH INTERN 0x80000100 0x100 -1 -1 -1 -1 -1 /end MEMORY_SEGMENT
                /end MOD_PAR
                /begin RECORD_LAYOUT RL_Ub FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
                /begin COMPU_METHOD cm_id "" IDENTICAL "%4.0" "" /end COMPU_METHOD
                /begin CHARACTERISTIC SKIP_ASCII "" ASCII 0x80000100 RL_Ub 0 cm_id 0 255 NUMBER 4 /end CHARACTERISTIC
                /begin CHARACTERISTIC KEEP_ONE "" VALUE 0x80000110 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
                /begin CHARACTERISTIC SKIP_CUBOID "" CUBOID 0x80000114 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
                /begin CHARACTERISTIC SKIP_BITFIELD "" VALUE 0x80000118 RL_Ub 0 cm_id 0 15 BIT_MASK 0x0F /end CHARACTERISTIC
                /begin CHARACTERISTIC KEEP_TWO "" VALUE 0x80000120 RL_Ub 0 cm_id 0 255 /end CHARACTERISTIC
              /end MODULE
            /end PROJECT
            """;

        A2lReadResult res = A2lReader.Read(Encoding.UTF8.GetBytes(a2l), bin);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal(2, res.Pack!.Maps.Count);
        Assert.Equal("KEEP_ONE", res.Pack.Maps[0].Name);
        Assert.Equal(1, res.Pack.Maps[0].Index);
        Assert.Equal("KEEP_TWO", res.Pack.Maps[1].Name);
        Assert.Equal(4, res.Pack.Maps[1].Index);
        Assert.Equal([0, 2, 3], res.Skipped.Select(s => s.Index).ToArray());
    }

    // Optional local real-world checks (set MAPPACK_FIXTURES_DIR to run)

    [Fact]
    public void OptionalLocalRealA2lRoundTripCheck()
    {
        string? fixturesDir = Environment.GetEnvironmentVariable("MAPPACK_FIXTURES_DIR");
        if (string.IsNullOrWhiteSpace(fixturesDir) || !Directory.Exists(fixturesDir))
            return;

        var enumOpts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MatchCasing = MatchCasing.CaseInsensitive,
        };

        foreach (string a2lPath in Directory.EnumerateFiles(fixturesDir, "*.a2l", enumOpts))
        {
            string? binPath = FindMatchingBin(a2lPath);
            if (binPath is null)
                continue;

            byte[] a2lBytes = File.ReadAllBytes(a2lPath);
            byte[] binBytes = File.ReadAllBytes(binPath);

            A2lReadResult res = A2lReader.Read(a2lBytes, binBytes);
            Assert.True(res.IsSuccess, $"Failed reading {a2lPath}: {res.Error}");
            Assert.NotNull(res.Pack);
            Assert.NotEmpty(res.Pack!.Maps);

            string title = Path.GetFileNameWithoutExtension(a2lPath);

            WriteResult xdf = XdfCodec.Write(res.Pack, new XdfWriteOptions
            {
                Title = title,
                BinSize = (uint)binBytes.Length,
                VerifyBin = binBytes,
            });
            Assert.True(xdf.IsSuccess, $"Failed writing XDF for {a2lPath}: {xdf.Error}");
            ReadResult xdfBack = XdfCodec.Read(xdf.Bytes!, binBytes.Length);
            Assert.True(xdfBack.IsSuccess, $"Failed reading back XDF for {a2lPath}: {xdfBack.Error}");
            Assert.Empty(xdfBack.Skipped);
            Assert.Equal(res.Pack.Maps.Count - xdf.Skipped.Count, xdfBack.Pack!.Maps.Count);

            KpWriteResult kp = KpCodec.Write292(
                res.Pack,
                new KpWriteOptions(title, (uint)binBytes.Length, KpNaming.DescriptionAsName, binBytes));
            Assert.True(kp.IsSuccess, $"Failed writing KP for {a2lPath}: {kp.Error}");
            Assert.Equal(res.Pack.Maps.Count - kp.Skipped.Count, kp.MapsWritten);

            ReadResult kpBack = KpCodec.Read(kp.Bytes, binBytes.Length);
            Assert.True(kpBack.IsSuccess, $"Failed reading back KP for {a2lPath}: {kpBack.Error}");
            Assert.Equal(kp.MapsWritten, kpBack.Pack!.Maps.Count);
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
}
