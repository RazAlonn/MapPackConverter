namespace MapPackCore;

/// <summary>Dimensionality of a calibration item.</summary>
public enum Shape
{
    Scalar,
    Curve,
    Map,
}

/// <summary>Informational note attached to a converted map.</summary>
public sealed record ConversionNote(string Message);

/// <summary>Record describing an item that was skipped rather than guessed.</summary>
public sealed record SkippedItem(int Index, string Name, string Reason);

/// <summary>Format-neutral calibration item (scalar, 1D curve, or 2D map).</summary>
public sealed record MapEntry
{
    public int Index { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Id { get; init; }
    public string Description { get; init; } = string.Empty;
    public string? Folder { get; init; }
    public Shape Shape { get; init; }
    public int Offset { get; init; }
    public int Rows { get; init; } = 1;
    public int Cols { get; init; } = 1;
    public bool ColumnMajor { get; init; }
    public CellType Cell { get; init; }
    public bool Signed { get; init; }
    public LinearScale Scale { get; init; } = LinearScale.Identity;
    public string Unit { get; init; } = string.Empty;
    public int Decimals { get; init; } = 2;
    public int DisplayRadix { get; init; } = 10;
    public double? Min { get; init; }
    public double? Max { get; init; }
    public Axis? X { get; init; }
    public Axis? Y { get; init; }
    public IReadOnlyList<ConversionNote> Notes { get; init; } = [];

    public long ByteSize => (long)Rows * Cols * Cell.ByteSize();

    /// <summary>Title used when writing: Name, else Id, else "Map N".</summary>
    public string DisplayTitle =>
        !string.IsNullOrWhiteSpace(Name) ? Name
        : !string.IsNullOrWhiteSpace(Id) ? Id
        : $"Map {Index + 1}";

    /// <summary>Reads all cell physical values in storage order, or returns null if the map lies outside <paramref name="bin"/>.</summary>
    public double[]? TryReadPhysicalValues(ReadOnlySpan<byte> bin)
    {
        if (Rows <= 0 || Cols <= 0 || Offset < 0)
            return null;

        long totalCells = (long)Rows * Cols;
        if (totalCells > int.MaxValue)
            return null;

        int step = Cell.ByteSize();
        long end = Offset + totalCells * step;
        if (end > bin.Length)
            return null;

        var values = new double[(int)totalCells];
        for (int i = 0; i < values.Length; i++)
        {
            if (!Cell.TryReadRaw(bin, Offset + i * step, Signed, out double raw))
                return null;
            values[i] = Scale.ToPhysical(raw);
        }

        return values;
    }

    internal static Shape TableShape(int rows, bool columnMajor, Axis? y) =>
        rows == 1 && !columnMajor && y is not DataAxis ? Shape.Curve : Shape.Map;
}
