using System.Buffers.Binary;

namespace MapPackCore;

/// <summary>Binary storage representation of a single map or axis cell.</summary>
public enum CellType
{
    U8,
    U16Hi,
    U16Lo,
    U32Hi,
    U32Lo,
    F32Hi,
    F32Lo,
}

/// <summary>Binary decoding and range helpers for <see cref="CellType"/>.</summary>
public static class CellTypeExtensions
{
    public static int ByteSize(this CellType cell) => cell switch
    {
        CellType.U8 => 1,
        CellType.U16Hi or CellType.U16Lo => 2,
        CellType.U32Hi or CellType.U32Lo or CellType.F32Hi or CellType.F32Lo => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(cell), cell, "Unknown cell type."),
    };

    public static bool IsLittleEndian(this CellType cell) =>
        cell is CellType.U16Lo or CellType.U32Lo or CellType.F32Lo;

    public static bool IsFloat(this CellType cell) =>
        cell is CellType.F32Hi or CellType.F32Lo;

    /// <summary>Reads one raw cell value at <paramref name="offset"/> in <paramref name="bin"/>.</summary>
    public static bool TryReadRaw(this CellType cell, ReadOnlySpan<byte> bin, int offset, bool signed, out double value)
    {
        int size = cell.ByteSize();
        if (offset < 0 || bin.Length - offset < size)
        {
            value = 0;
            return false;
        }

        ReadOnlySpan<byte> slice = bin.Slice(offset, size);
        value = cell switch
        {
            CellType.U8 => signed ? (double)(sbyte)slice[0] : slice[0],
            CellType.U16Hi => signed ? (double)BinaryPrimitives.ReadInt16BigEndian(slice) : BinaryPrimitives.ReadUInt16BigEndian(slice),
            CellType.U16Lo => signed ? (double)BinaryPrimitives.ReadInt16LittleEndian(slice) : BinaryPrimitives.ReadUInt16LittleEndian(slice),
            CellType.U32Hi => signed ? (double)BinaryPrimitives.ReadInt32BigEndian(slice) : BinaryPrimitives.ReadUInt32BigEndian(slice),
            CellType.U32Lo => signed ? (double)BinaryPrimitives.ReadInt32LittleEndian(slice) : BinaryPrimitives.ReadUInt32LittleEndian(slice),
            CellType.F32Hi => (double)BinaryPrimitives.ReadSingleBigEndian(slice),
            CellType.F32Lo => (double)BinaryPrimitives.ReadSingleLittleEndian(slice),
            _ => throw new ArgumentOutOfRangeException(nameof(cell), cell, "Unknown cell type."),
        };

        return true;
    }

    /// <summary>Returns the raw numeric range representable by one cell.</summary>
    public static (double Min, double Max) RawRange(this CellType cell, bool signed) => cell switch
    {
        CellType.U8 => signed ? ((double)sbyte.MinValue, (double)sbyte.MaxValue) : ((double)byte.MinValue, (double)byte.MaxValue),
        CellType.U16Hi or CellType.U16Lo => signed ? ((double)short.MinValue, (double)short.MaxValue) : ((double)ushort.MinValue, (double)ushort.MaxValue),
        CellType.U32Hi or CellType.U32Lo => signed ? ((double)int.MinValue, (double)int.MaxValue) : ((double)uint.MinValue, (double)uint.MaxValue),
        CellType.F32Hi or CellType.F32Lo => (-(double)float.MaxValue, (double)float.MaxValue),
        _ => throw new ArgumentOutOfRangeException(nameof(cell), cell, "Unknown cell type."),
    };
}
