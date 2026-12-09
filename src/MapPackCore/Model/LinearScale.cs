namespace MapPackCore;

/// <summary>Linear conversion from raw stored cell value to physical value: <c>raw * Factor + Offset</c>.</summary>
public readonly record struct LinearScale(double Factor, double Offset)
{
    public static LinearScale Identity => new(1.0, 0.0);

    public bool IsFinite => double.IsFinite(Factor) && double.IsFinite(Offset);

    public double ToPhysical(double raw) => raw * Factor + Offset;

    /// <summary>Physical range across a cell's full raw range, ordered as (Min, Max).</summary>
    public (double Min, double Max) Range(CellType cell, bool signed)
    {
        var (lo, hi) = cell.RawRange(signed);
        double a = ToPhysical(lo);
        double b = ToPhysical(hi);
        return a <= b ? (a, b) : (b, a);
    }

    /// <summary>Checks that the scale has a finite non-zero factor and finite physical bounds over the cell.</summary>
    public bool HasFiniteRange(CellType cell, bool signed)
    {
        if (!IsFinite || Factor == 0.0)
            return false;

        var (min, max) = Range(cell, signed);
        return double.IsFinite(min) && double.IsFinite(max);
    }
}
