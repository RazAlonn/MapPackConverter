namespace MapPackCore.A2l;

internal enum A2lDataType : byte
{
    UByte,
    SByte,
    UWord,
    SWord,
    ULong,
    SLong,
    Float32Ieee,
    AUInt64,
    AInt64,
    Float64Ieee,
    Float16Ieee,
}

internal enum A2lCharKind : byte
{
    Value,
    Curve,
    Map,
    Cuboid,
    Cube4,
    Cube5,
    ValBlk,
    Ascii,
}

internal enum A2lAxisAttr : byte
{
    StdAxis,
    ComAxis,
    FixAxis,
    ResAxis,
    CurveAxis,
}

internal enum A2lCompuKind : byte
{
    Identical,
    RatFunc,
    Linear,
    Form,
    TabIntp,
    TabNoIntp,
    TabVerb,
}

internal enum A2lLayoutAxis : byte
{
    None,
    X,
    Y,
    Z,
    Axis4,
    Axis5,
    W,
}

internal enum A2lLayoutItemKind : byte
{
    FncValues,
    AxisPts,
    NoAxisPts,
    SrcAddr,
    Offset,
    ShiftOp,
    DistOp,
    RipAddr,
    AxisRescale,
    NoRescale,
    Identification,
    Reserved,
}

internal enum A2lIndexMode : byte
{
    None,
    RowDir,
    ColumnDir,
    AlternateCurves,
    AlternateWithX,
    AlternateWithY,
    IndexIncr,
    IndexDecr,
}

internal readonly record struct A2lAlignment(
    uint Byte = 1,
    uint Word = 2,
    uint Long = 4,
    uint Float32 = 4,
    uint Float64 = 8,
    uint Int64 = 8,
    uint Float16 = 2)
{
    public A2lAlignment()
        : this(1, 2, 4, 4, 8, 8, 2)
    {
    }

    public static A2lAlignment Default => new();

    public uint Of(A2lDataType dtype) => dtype switch
    {
        A2lDataType.UByte or A2lDataType.SByte => Byte,
        A2lDataType.UWord or A2lDataType.SWord => Word,
        A2lDataType.ULong or A2lDataType.SLong => Long,
        A2lDataType.Float32Ieee => Float32,
        A2lDataType.Float64Ieee => Float64,
        A2lDataType.AUInt64 or A2lDataType.AInt64 => Int64,
        A2lDataType.Float16Ieee => Float16,
        _ => 1,
    };
}

internal readonly record struct A2lAlignmentOverride(
    uint? Byte = null,
    uint? Word = null,
    uint? Long = null,
    uint? Float32 = null,
    uint? Float64 = null,
    uint? Int64 = null,
    uint? Float16 = null)
{
    public A2lAlignment ApplyTo(A2lAlignment baseAlignment) => new(
        Byte: Byte ?? baseAlignment.Byte,
        Word: Word ?? baseAlignment.Word,
        Long: Long ?? baseAlignment.Long,
        Float32: Float32 ?? baseAlignment.Float32,
        Float64: Float64 ?? baseAlignment.Float64,
        Int64: Int64 ?? baseAlignment.Int64,
        Float16: Float16 ?? baseAlignment.Float16);
}

internal sealed record A2lMemorySegment(
    string Name,
    string LongId,
    string PrgType,
    string MemoryType,
    string Attribute,
    uint Address,
    uint Size,
    IReadOnlyList<long> Offsets);

internal abstract record A2lFixAxis;

internal sealed record A2lFixAxisPar(double Offset, int Shift, uint Count) : A2lFixAxis;

internal sealed record A2lFixAxisParDist(double Offset, double Distance, uint Count) : A2lFixAxis;

internal sealed record A2lFixAxisParList(IReadOnlyList<double> Values) : A2lFixAxis;

internal sealed record A2lAxisDescr
{
    public A2lAxisAttr Attr { get; init; }
    public string InputQuantity { get; init; } = string.Empty;
    public string Conversion { get; init; } = string.Empty;
    public uint MaxAxisPoints { get; init; }
    public double LowerLimit { get; init; }
    public double UpperLimit { get; init; }
    public string? AxisPtsRef { get; init; }
    public string? CurveAxisRef { get; init; }
    public A2lFixAxis? FixAxis { get; init; }
    public bool? ByteOrderBigEndian { get; init; }
    public string? Deposit { get; init; }
    public string? Format { get; init; }
    public double? MaxGrad { get; init; }
    public double? ExtendedLower { get; init; }
    public double? ExtendedUpper { get; init; }
    public string? PhysUnit { get; init; }
    public bool ReadOnly { get; init; }
    public int Line { get; init; }

    public bool ContentEquals(A2lAxisDescr other)
    {
        if (Attr != other.Attr
            || InputQuantity != other.InputQuantity
            || Conversion != other.Conversion
            || MaxAxisPoints != other.MaxAxisPoints
            || LowerLimit != other.LowerLimit
            || UpperLimit != other.UpperLimit
            || AxisPtsRef != other.AxisPtsRef
            || CurveAxisRef != other.CurveAxisRef
            || ByteOrderBigEndian != other.ByteOrderBigEndian
            || Deposit != other.Deposit
            || Format != other.Format
            || MaxGrad != other.MaxGrad
            || ExtendedLower != other.ExtendedLower
            || ExtendedUpper != other.ExtendedUpper
            || PhysUnit != other.PhysUnit
            || ReadOnly != other.ReadOnly)
        {
            return false;
        }

        return (FixAxis, other.FixAxis) switch
        {
            (null, null) => true,
            (A2lFixAxisParList a, A2lFixAxisParList b) => a.Values.SequenceEqual(b.Values),
            (A2lFixAxis a, A2lFixAxis b) => a.Equals(b),
            _ => false,
        };
    }
}

internal sealed record A2lCharacteristic
{
    public string Name { get; init; } = string.Empty;
    public string LongDescription { get; init; } = string.Empty;
    public A2lCharKind Kind { get; init; }
    public uint Address { get; init; }
    public string Deposit { get; init; } = string.Empty;
    public double MaxDiff { get; init; }
    public string Conversion { get; init; } = string.Empty;
    public double LowerLimit { get; init; }
    public double UpperLimit { get; init; }
    public string LowerLimitText { get; init; } = string.Empty;
    public string UpperLimitText { get; init; } = string.Empty;
    public uint? Number { get; init; }
    public IReadOnlyList<uint>? MatrixDim { get; init; }
    public ulong? BitMask { get; init; }
    public bool? ByteOrderBigEndian { get; init; }
    public double? ExtendedLower { get; init; }
    public double? ExtendedUpper { get; init; }
    public string? Format { get; init; }
    public string? DisplayIdentifier { get; init; }
    public string? PhysUnit { get; init; }
    public bool ReadOnly { get; init; }
    public IReadOnlyList<A2lAxisDescr> Axes { get; init; } = [];
    public int Line { get; init; }

    public bool ContentEquals(A2lCharacteristic other)
    {
        if (Name != other.Name
            || LongDescription != other.LongDescription
            || Kind != other.Kind
            || Address != other.Address
            || Deposit != other.Deposit
            || MaxDiff != other.MaxDiff
            || Conversion != other.Conversion
            || LowerLimit != other.LowerLimit
            || UpperLimit != other.UpperLimit
            || Number != other.Number
            || BitMask != other.BitMask
            || ByteOrderBigEndian != other.ByteOrderBigEndian
            || ExtendedLower != other.ExtendedLower
            || ExtendedUpper != other.ExtendedUpper
            || Format != other.Format
            || DisplayIdentifier != other.DisplayIdentifier
            || PhysUnit != other.PhysUnit
            || ReadOnly != other.ReadOnly
            || Axes.Count != other.Axes.Count)
        {
            return false;
        }

        if (MatrixDim is null != other.MatrixDim is null)
            return false;
        if (MatrixDim is not null && !MatrixDim.SequenceEqual(other.MatrixDim!))
            return false;

        for (int i = 0; i < Axes.Count; i++)
        {
            if (!Axes[i].ContentEquals(other.Axes[i]))
                return false;
        }

        return true;
    }
}

internal sealed record A2lAxisPts
{
    public string Name { get; init; } = string.Empty;
    public string LongDescription { get; init; } = string.Empty;
    public uint Address { get; init; }
    public string InputQuantity { get; init; } = string.Empty;
    public string Deposit { get; init; } = string.Empty;
    public double MaxDiff { get; init; }
    public string Conversion { get; init; } = string.Empty;
    public uint MaxAxisPoints { get; init; }
    public double LowerLimit { get; init; }
    public double UpperLimit { get; init; }
    public bool? ByteOrderBigEndian { get; init; }
    public string? DepositMode { get; init; }
    public string? Format { get; init; }
    public string? PhysUnit { get; init; }
    public bool ReadOnly { get; init; }
    public int Line { get; init; }

    public bool ContentEquals(A2lAxisPts other) =>
        Name == other.Name
        && LongDescription == other.LongDescription
        && Address == other.Address
        && InputQuantity == other.InputQuantity
        && Deposit == other.Deposit
        && MaxDiff == other.MaxDiff
        && Conversion == other.Conversion
        && MaxAxisPoints == other.MaxAxisPoints
        && LowerLimit == other.LowerLimit
        && UpperLimit == other.UpperLimit
        && ByteOrderBigEndian == other.ByteOrderBigEndian
        && DepositMode == other.DepositMode
        && Format == other.Format
        && PhysUnit == other.PhysUnit
        && ReadOnly == other.ReadOnly;
}

internal sealed record A2lCompuMethod
{
    public string Name { get; init; } = string.Empty;
    public string LongDescription { get; init; } = string.Empty;
    public A2lCompuKind Kind { get; init; }
    public string Format { get; init; } = string.Empty;
    public string Unit { get; init; } = string.Empty;
    public IReadOnlyList<double>? Coeffs { get; init; }
    public (double A, double B)? CoeffsLinear { get; init; }
    public string? CompuTabRef { get; init; }
    public string? Formula { get; init; }
    public string? FormulaInv { get; init; }
    public int Line { get; init; }

    public bool ContentEquals(A2lCompuMethod other)
    {
        if (Name != other.Name
            || Kind != other.Kind
            || Format != other.Format
            || Unit != other.Unit
            || CoeffsLinear != other.CoeffsLinear
            || CompuTabRef != other.CompuTabRef
            || Formula != other.Formula
            || FormulaInv != other.FormulaInv)
        {
            return false;
        }

        if (Coeffs is null && other.Coeffs is null)
            return true;
        if (Coeffs is null || other.Coeffs is null || Coeffs.Count != other.Coeffs.Count)
            return false;

        for (int i = 0; i < Coeffs.Count; i++)
        {
            if (Coeffs[i] != other.Coeffs[i])
                return false;
        }

        return true;
    }
}

internal sealed record A2lCompuTab(
    string Name,
    bool Interpolate,
    IReadOnlyList<(double Raw, double Phys)> Pairs,
    string? DefaultValue,
    double? DefaultNumeric)
{
    public bool ContentEquals(A2lCompuTab other)
    {
        if (Name != other.Name
            || Interpolate != other.Interpolate
            || DefaultValue != other.DefaultValue
            || DefaultNumeric != other.DefaultNumeric
            || Pairs.Count != other.Pairs.Count)
        {
            return false;
        }

        for (int i = 0; i < Pairs.Count; i++)
        {
            if (Pairs[i] != other.Pairs[i])
                return false;
        }

        return true;
    }
}

internal sealed record A2lCompuVTab(
    string Name,
    IReadOnlyList<(double Value, string Text)> Pairs,
    string? DefaultValue)
{
    public bool ContentEquals(A2lCompuVTab other)
    {
        if (Name != other.Name
            || DefaultValue != other.DefaultValue
            || Pairs.Count != other.Pairs.Count)
        {
            return false;
        }

        for (int i = 0; i < Pairs.Count; i++)
        {
            if (Pairs[i] != other.Pairs[i])
                return false;
        }

        return true;
    }
}

internal sealed record A2lCompuVTabRange(
    string Name,
    IReadOnlyList<(double Min, double Max, string Text)> Triples,
    string? DefaultValue)
{
    public bool ContentEquals(A2lCompuVTabRange other)
    {
        if (Name != other.Name
            || DefaultValue != other.DefaultValue
            || Triples.Count != other.Triples.Count)
        {
            return false;
        }

        for (int i = 0; i < Triples.Count; i++)
        {
            if (Triples[i] != other.Triples[i])
                return false;
        }

        return true;
    }
}

internal readonly record struct A2lLayoutItem(
    uint Position,
    A2lLayoutItemKind Kind,
    A2lLayoutAxis Axis,
    A2lDataType DataType,
    A2lIndexMode IndexMode,
    string Addressing,
    uint? MaxPairs = null);

internal sealed record A2lRecordLayout
{
    public string Name { get; init; } = string.Empty;
    public IReadOnlyList<A2lLayoutItem> Items { get; init; } = [];
    public IReadOnlyDictionary<A2lLayoutAxis, uint> FixNoAxisPts { get; init; } = new Dictionary<A2lLayoutAxis, uint>();
    public bool StaticRecordLayout { get; init; }
    public bool StaticAddressOffsets { get; init; }
    public A2lAlignmentOverride? AlignmentOverride { get; init; }
    public int Line { get; init; }

    public bool ContentEquals(A2lRecordLayout other)
    {
        if (Name != other.Name
            || StaticRecordLayout != other.StaticRecordLayout
            || StaticAddressOffsets != other.StaticAddressOffsets
            || AlignmentOverride != other.AlignmentOverride
            || Items.Count != other.Items.Count
            || FixNoAxisPts.Count != other.FixNoAxisPts.Count)
        {
            return false;
        }

        for (int i = 0; i < Items.Count; i++)
        {
            if (Items[i] != other.Items[i])
                return false;
        }

        foreach (var (axis, count) in FixNoAxisPts)
        {
            if (!other.FixNoAxisPts.TryGetValue(axis, out uint otherCount) || otherCount != count)
                return false;
        }

        return true;
    }
}

internal sealed record A2lFunction(
    string Name,
    string LongId,
    IReadOnlyList<string> DefCharacteristics,
    IReadOnlyList<string> RefCharacteristics,
    IReadOnlyList<string> SubFunctions,
    int Line);

internal sealed record A2lGroup(
    string Name,
    string LongId,
    bool IsRoot,
    IReadOnlyList<string> RefCharacteristics,
    IReadOnlyList<string> SubGroups,
    IReadOnlyList<string> FunctionNames,
    int Line);

internal sealed record A2lDocument
{
    public bool IsBigEndian { get; init; }
    public bool HasExplicitByteOrder { get; init; }
    public A2lAlignment Alignment { get; init; } = A2lAlignment.Default;
    public string? DefaultDepositMode { get; init; }
    public long EcuCalibrationOffset { get; init; }
    public uint? EpkAddress { get; init; }
    public string? Epk { get; init; }
    public IReadOnlyList<A2lMemorySegment> Segments { get; init; } = [];
    public IReadOnlyList<A2lCharacteristic> Characteristics { get; init; } = [];
    public IReadOnlyDictionary<string, A2lAxisPts> AxisPts { get; init; } = new Dictionary<string, A2lAxisPts>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, A2lRecordLayout> RecordLayouts { get; init; } = new Dictionary<string, A2lRecordLayout>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, A2lCompuMethod> CompuMethods { get; init; } = new Dictionary<string, A2lCompuMethod>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, A2lCompuTab> CompuTabs { get; init; } = new Dictionary<string, A2lCompuTab>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, A2lCompuVTab> CompuVTabs { get; init; } = new Dictionary<string, A2lCompuVTab>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, A2lCompuVTabRange> CompuVTabRanges { get; init; } = new Dictionary<string, A2lCompuVTabRange>(StringComparer.Ordinal);
    public IReadOnlyList<A2lFunction> Functions { get; init; } = [];
    public IReadOnlyList<A2lGroup> Groups { get; init; } = [];
}

internal sealed record A2lParseResult
{
    public bool IsSuccess => Error is null && Document is not null;
    public string? Error { get; init; }
    public A2lDocument? Document { get; init; }

    public static A2lParseResult Ok(A2lDocument document) => new() { Document = document };
    public static A2lParseResult Fail(string error) => new() { Error = error };
}
