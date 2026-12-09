using System.Buffers.Binary;

namespace MapPackCore.Kp;

/// <summary>Bounds-checked little-endian binary reader over a byte span. Never throws on truncated input.</summary>
internal ref struct BinCursor
{
    private readonly ReadOnlySpan<byte> _data;
    private int _pos;

    public BinCursor(ReadOnlySpan<byte> data, int start = 0)
    {
        _data = data;
        _pos = Math.Clamp(start, 0, data.Length);
    }

    public readonly int Position => _pos;

    public readonly int Remaining => _data.Length - _pos;

    public bool TryReadU8(out byte value)
    {
        if (_data.Length - _pos < 1)
        {
            value = 0;
            return false;
        }

        value = _data[_pos++];
        return true;
    }

    public bool TryReadU16(out ushort value)
    {
        if (!TryReadSlice(2, out var slice))
        {
            value = 0;
            return false;
        }

        value = BinaryPrimitives.ReadUInt16LittleEndian(slice);
        return true;
    }

    public bool TryReadU32(out uint value)
    {
        if (!TryReadSlice(4, out var slice))
        {
            value = 0;
            return false;
        }

        value = BinaryPrimitives.ReadUInt32LittleEndian(slice);
        return true;
    }

    public bool TryReadI32(out int value)
    {
        if (!TryReadSlice(4, out var slice))
        {
            value = 0;
            return false;
        }

        value = BinaryPrimitives.ReadInt32LittleEndian(slice);
        return true;
    }

    public bool TryReadF64(out double value)
    {
        if (!TryReadSlice(8, out var slice))
        {
            value = 0;
            return false;
        }

        value = BinaryPrimitives.ReadDoubleLittleEndian(slice);
        return true;
    }

    public bool TryReadSlice(int length, out ReadOnlySpan<byte> slice)
    {
        if (length < 0 || _data.Length - _pos < length)
        {
            slice = default;
            return false;
        }

        slice = _data.Slice(_pos, length);
        _pos += length;
        return true;
    }

    public bool TrySkip(int length)
    {
        if (length < 0 || _data.Length - _pos < length)
            return false;

        _pos += length;
        return true;
    }

    /// <summary>Skips a length-prefixed NUL-terminated string: i32 byte length; if &gt; 0, followed by that many bytes and a NUL byte.</summary>
    public bool TrySkipNullTerminatedString(int maxBytes)
    {
        if (!TryReadI32(out int length) || length < 0 || length > maxBytes)
            return false;

        if (length == 0)
            return true;

        return TrySkip(length) && TryReadU8(out byte nul) && nul == 0;
    }

    public static bool TryReadU32At(ReadOnlySpan<byte> data, int offset, out uint value)
    {
        if (offset < 0 || data.Length - offset < 4)
        {
            value = 0;
            return false;
        }

        value = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
        return true;
    }
}
