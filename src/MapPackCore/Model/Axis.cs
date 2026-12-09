namespace MapPackCore;

/// <summary>Discriminated hierarchy representing a map or curve axis.</summary>
public abstract record Axis
{
    private protected Axis() { }

    public abstract int Count { get; }

    public string Name { get; init; } = string.Empty;

    public string Unit { get; init; } = string.Empty;
}

/// <summary>Axis whose breakpoints are stored directly in the BIN file.</summary>
public sealed record DataAxis : Axis
{
    public DataAxis(
        int offset,
        CellType cell,
        bool signed,
        int count,
        LinearScale scale,
        string unit = "",
        int decimals = 2,
        bool isShared = false,
        bool reverse = false,
        bool reciprocal = false,
        string name = "")
    {
        Offset = offset;
        Cell = cell;
        Signed = signed;
        Count = count;
        Scale = scale;
        Unit = unit;
        Decimals = decimals;
        IsShared = isShared;
        Reverse = reverse;
        Reciprocal = reciprocal;
        Name = name;
    }

    public int Offset { get; init; }
    public CellType Cell { get; init; }
    public bool Signed { get; init; }
    public override int Count { get; }
    public LinearScale Scale { get; init; }
    public int Decimals { get; init; }
    public bool IsShared { get; init; }
    public bool Reverse { get; init; }
    public bool Reciprocal { get; init; }

    public long ByteSize => (long)Count * Cell.ByteSize();
}

/// <summary>Axis defined by fixed text labels (and optional parsed numeric breakpoints), not stored in the BIN.</summary>
public sealed record LabelAxis : Axis
{
    public LabelAxis(
        IReadOnlyList<string> labels,
        string unit = "",
        IReadOnlyList<double>? numericValues = null,
        string name = "")
    {
        Labels = labels;
        Unit = unit;
        NumericValues = numericValues;
        Name = name;
    }

    public IReadOnlyList<string> Labels { get; init; }
    public IReadOnlyList<double>? NumericValues { get; init; }
    public override int Count => Labels.Count;
}

/// <summary>Implicit index axis (0, 1, 2, ...), optionally carrying a linear scale and unit.</summary>
public sealed record IndexAxis : Axis
{
    public IndexAxis(
        int count,
        LinearScale? scale = null,
        string unit = "",
        int decimals = 0,
        string name = "")
    {
        Count = count;
        Scale = scale;
        Unit = unit;
        Decimals = decimals;
        Name = name;
    }

    public override int Count { get; }
    public LinearScale? Scale { get; init; }
    public int Decimals { get; init; }
}
