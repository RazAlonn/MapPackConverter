using System.Buffers.Binary;

namespace MapPackCore.Kp;

/// <summary>Growable little-endian byte buffer for binary KP serialization.</summary>
internal sealed class ByteBuf
{
    private byte[] _buffer;
    private int _length;

    public ByteBuf(int initialCapacity)
    {
        _buffer = new byte[Math.Clamp(initialCapacity, 64, Array.MaxLength)];
    }

    public int Length => _length;

    public ReadOnlySpan<byte> AsSpan() => _buffer.AsSpan(0, _length);

    public byte[] ToArray() => _buffer.AsSpan(0, _length).ToArray();

    public void WriteU8(byte v)
    {
        EnsureCapacity(1);
        _buffer[_length++] = v;
    }

    public void WriteI16(short v)
    {
        EnsureCapacity(2);
        BinaryPrimitives.WriteInt16LittleEndian(_buffer.AsSpan(_length, 2), v);
        _length += 2;
    }

    public void WriteU32(uint v)
    {
        EnsureCapacity(4);
        BinaryPrimitives.WriteUInt32LittleEndian(_buffer.AsSpan(_length, 4), v);
        _length += 4;
    }

    public void WriteI32(int v)
    {
        EnsureCapacity(4);
        BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_length, 4), v);
        _length += 4;
    }

    public void WriteI64(long v)
    {
        EnsureCapacity(8);
        BinaryPrimitives.WriteInt64LittleEndian(_buffer.AsSpan(_length, 8), v);
        _length += 8;
    }

    public void WriteF64(double v)
    {
        EnsureCapacity(8);
        BinaryPrimitives.WriteDoubleLittleEndian(_buffer.AsSpan(_length, 8), v);
        _length += 8;
    }

    public void WriteBytes(ReadOnlySpan<byte> src)
    {
        if (src.IsEmpty)
            return;
        EnsureCapacity(src.Length);
        src.CopyTo(_buffer.AsSpan(_length, src.Length));
        _length += src.Length;
    }

    public void WriteZeros(int count)
    {
        if (count <= 0)
            return;
        EnsureCapacity(count);
        _buffer.AsSpan(_length, count).Clear();
        _length += count;
    }

    public void PatchU32(int offset, uint v) =>
        BinaryPrimitives.WriteUInt32LittleEndian(_buffer.AsSpan(offset, 4), v);

    private void EnsureCapacity(int additional)
    {
        if (additional < 0)
            throw new ArgumentOutOfRangeException(nameof(additional));

        long needed = (long)_length + additional;
        if (needed <= _buffer.Length)
            return;

        if (needed > Array.MaxLength)
            throw new InvalidOperationException("Buffer capacity exceeds maximum supported array length.");

        long doubled = (long)_buffer.Length * 2;
        int newCapacity = (int)Math.Min(Math.Max(doubled, needed), Array.MaxLength);
        Array.Resize(ref _buffer, newCapacity);
    }
}
