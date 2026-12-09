using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace MapPackCore.Kp;

/// <summary>Shared WinOLS KP header, ZIP "intern" extraction, IEEE CRC-32, CP-1252 decoding, and cell helpers.</summary>
internal static class KpContainer
{
    public const uint Version292 = 292;
    public const uint ModernHeaderEra = 250;
    public const byte PackFlag = 0x01;
    public const ushort ZipMethodStored = 0;
    public const ushort ZipMethodDeflate = 8;
    public const uint FolderMark = 0x9863_8811;
    public const int MaxInnerBytes = 64 * 1024 * 1024;

    public static ReadOnlySpan<byte> Magic => "WinOLS File"u8;
    public static ReadOnlySpan<byte> PackMark => [0x77, 0x33, 0x88, 0x11];
    public static ReadOnlySpan<byte> ZipLocal => "PK\x03\x04"u8;
    public static ReadOnlySpan<byte> ZipCentral => "PK\x01\x02"u8;
    public static ReadOnlySpan<byte> ZipEnd => "PK\x05\x06"u8;
    public static ReadOnlySpan<byte> EntryName => "intern"u8;

    private static readonly uint[] Crc32Table = BuildCrc32Table();

    // Windows-1252 mapping for 0x80..0x9F; undefined code points become U+FFFD rather than guessing.
    private static readonly char[] Cp1252High =
    [
        '\u20AC', '\uFFFD', '\u201A', '\u0192', '\u201E', '\u2026', '\u2020', '\u2021',
        '\u02C6', '\u2030', '\u0160', '\u2039', '\u0152', '\uFFFD', '\u017D', '\uFFFD',
        '\uFFFD', '\u2018', '\u2019', '\u201C', '\u201D', '\u2022', '\u2013', '\u2014',
        '\u02DC', '\u2122', '\u0161', '\u203A', '\u0153', '\uFFFD', '\u017E', '\u0178',
    ];

    /// <summary>Parses the shared WinOLS KP header and verifies the embedded file-length field on modern packs.</summary>
    public static bool TryReadHeaderVersion(ReadOnlySpan<byte> file, out uint version, out string? error)
    {
        version = 0;
        var cursor = new BinCursor(file);

        if (!cursor.TryReadU32(out uint magicLen) ||
            magicLen != (uint)Magic.Length ||
            !cursor.TryReadSlice(Magic.Length, out var magicSlice) ||
            !magicSlice.SequenceEqual(Magic) ||
            !cursor.TryReadU8(out byte nul) ||
            nul != 0 ||
            !cursor.TryReadU32(out version) ||
            version == 0)
        {
            error = "This is not a WinOLS map pack (KP) file.";
            return false;
        }

        if (version >= ModernHeaderEra)
        {
            if (!cursor.TryReadU32(out uint saidSize))
            {
                error = "This is not a WinOLS map pack (KP) file.";
                return false;
            }

            if (saidSize != 0 && saidSize != (uint)file.Length)
            {
                error = $"The file is {file.Length} bytes but says it should be {saidSize}: it is cut short or changed.";
                return false;
            }
        }

        error = null;
        return true;
    }

    /// <summary>Extracts and strictly verifies the single ZIP entry "intern" (deflate or stored + IEEE CRC-32).</summary>
    public static bool TryReadZipEntry(ReadOnlySpan<byte> zip, out byte[] inner, out string? error)
    {
        inner = [];
        var c = new BinCursor(zip);

        if (!c.TryReadSlice(4, out var sig) || !sig.SequenceEqual(ZipLocal))
        {
            error = "The map list inside the KP file is not as expected: no zip entry header.";
            return false;
        }

        if (!c.TryReadU16(out _) || // version needed
            !c.TryReadU16(out ushort flags) ||
            !c.TryReadU16(out ushort method) ||
            !c.TryReadU16(out _) || // mod time
            !c.TryReadU16(out _) || // mod date
            !c.TryReadU32(out uint crc) ||
            !c.TryReadU32(out uint packed) ||
            !c.TryReadU32(out uint size) ||
            !c.TryReadU16(out ushort nameLen) ||
            !c.TryReadU16(out ushort extraLen))
        {
            error = "The map list ends too early in the zip header.";
            return false;
        }

        if (!c.TryReadSlice(nameLen, out var entryName) || !entryName.SequenceEqual(EntryName))
        {
            error = "The map list inside the KP file is not as expected: the zip entry is not \"intern\".";
            return false;
        }

        if (!c.TrySkip(extraLen))
        {
            error = "The map list ends too early in the zip extra field.";
            return false;
        }

        // Bit 0: encrypted; bit 3: data descriptor; bit 6: strong encryption; bit 13: encrypted central directory.
        if ((flags & 0x2049) != 0)
        {
            error = "The map list inside the KP file is locked (encrypted) or uses an unsupported zip descriptor.";
            return false;
        }

        if (method is not (ZipMethodStored or ZipMethodDeflate))
        {
            error = $"The zip entry uses unsupported compression method {method}.";
            return false;
        }

        if (size > MaxInnerBytes)
        {
            error = $"The map list claims {size} unpacked bytes, exceeding the {MaxInnerBytes} byte limit.";
            return false;
        }

        if (method == ZipMethodStored && packed != size)
        {
            error = "The map list inside the KP file is not as expected: the unpacked size differs from the zip's.";
            return false;
        }

        if (packed > (uint)c.Remaining || !c.TryReadSlice((int)packed, out var data))
        {
            error = "The map list ends too early inside the zip entry payload.";
            return false;
        }

        // Validate central directory and EOCD framing before allocating or inflating payload.
        int centralAt = c.Position;
        if (!c.TryReadSlice(4, out var cSig) || !cSig.SequenceEqual(ZipCentral))
        {
            error = "The map list inside the KP file is not as expected: no zip directory after the entry.";
            return false;
        }

        if (!c.TrySkip(4) || // made by, needed
            !c.TryReadU16(out ushort cFlags) ||
            !c.TryReadU16(out ushort cMethod) ||
            !c.TrySkip(4) || // time, date
            !c.TryReadU32(out uint cCrc) ||
            !c.TryReadU32(out uint cPacked) ||
            !c.TryReadU32(out uint cSize) ||
            !c.TryReadU16(out ushort cNameLen) ||
            !c.TryReadU16(out ushort cExtraLen) ||
            !c.TryReadU16(out ushort cCommentLen) ||
            !c.TrySkip(8) || // disk, internal/external attributes
            !c.TryReadU32(out uint cOffset) ||
            !c.TryReadSlice(cNameLen, out var cName) ||
            !c.TrySkip(cExtraLen) ||
            !c.TrySkip(cCommentLen))
        {
            error = "The map list ends too early in the zip central directory.";
            return false;
        }

        if (cFlags != flags || cMethod != method || cPacked != packed || cSize != size || cOffset != 0 || !cName.SequenceEqual(EntryName))
        {
            error = "The map list inside the KP file is not as expected: the zip directory does not match the entry.";
            return false;
        }

        int endAt = c.Position;
        if (!c.TryReadSlice(4, out var eSig) || !eSig.SequenceEqual(ZipEnd))
        {
            error = "The map list inside the KP file is not as expected: no zip end record.";
            return false;
        }

        if (!c.TryReadU16(out ushort disk) ||
            !c.TryReadU16(out ushort dirDisk) ||
            !c.TryReadU16(out ushort here) ||
            !c.TryReadU16(out ushort total) ||
            !c.TryReadU32(out uint dirSize) ||
            !c.TryReadU32(out uint dirOffset) ||
            !c.TryReadU16(out ushort commentLen) ||
            !c.TrySkip(commentLen))
        {
            error = "The map list ends too early in the zip end record.";
            return false;
        }

        uint expectedDirSize = (uint)(endAt - centralAt);
        uint expectedDirOffset = (uint)centralAt;
        if (disk != 0 || dirDisk != 0 || here != 1 || total != 1 ||
            dirSize != expectedDirSize || dirOffset != expectedDirOffset || c.Remaining != 0)
        {
            error = "The map list inside the KP file is not as expected: the zip end record does not match.";
            return false;
        }

        int expectedSize = (int)size;
        byte[] unpacked;
        if (method == ZipMethodStored)
        {
            unpacked = data.ToArray();
        }
        else if (!TryInflateExact(data, expectedSize, out unpacked, out error))
        {
            return false;
        }

        uint gotCrc = ComputeCrc32(unpacked);
        if (gotCrc != crc)
        {
            error = $"The map list does not match its own CRC-32 check value (file says {crc:X8}, content gives {gotCrc:X8}): the file is damaged.";
            return false;
        }

        if (cCrc != crc)
        {
            error = "The map list inside the KP file is not as expected: the zip directory does not match the entry.";
            return false;
        }

        inner = unpacked;
        error = null;
        return true;
    }

    /// <summary>Builds a single-entry "intern" ZIP archive (raw deflate, IEEE CRC-32, format-292 metadata).</summary>
    public static bool TryBuildZipEntry(ReadOnlySpan<byte> intern, out byte[] zip, out string? error)
    {
        byte[] packed;
        using (var compressedStream = new MemoryStream(Math.Max(64, intern.Length / 2)))
        {
            using (var deflate = new DeflateStream(compressedStream, CompressionLevel.SmallestSize, leaveOpen: true))
            {
                deflate.Write(intern);
            }

            packed = compressedStream.ToArray();
        }

        ushort nameLen = (ushort)EntryName.Length;
        long localLen = 30L + nameLen + packed.Length;
        long centralLen = 46L + nameLen;
        long totalLen = localLen + centralLen + 22L;
        if (totalLen > Array.MaxLength)
        {
            zip = [];
            error = "KP ZIP archive exceeds maximum array size.";
            return false;
        }

        uint crc = ComputeCrc32(intern);
        uint packedLen = (uint)packed.Length;
        uint sizeLen = (uint)intern.Length;

        byte[] z = new byte[(int)totalLen];
        int pos = 0;

        void WriteBytes(ReadOnlySpan<byte> src) { src.CopyTo(z.AsSpan(pos, src.Length)); pos += src.Length; }
        void WriteU16(ushort v) { BinaryPrimitives.WriteUInt16LittleEndian(z.AsSpan(pos, 2), v); pos += 2; }
        void WriteU32(uint v) { BinaryPrimitives.WriteUInt32LittleEndian(z.AsSpan(pos, 4), v); pos += 4; }

        // Local file header
        WriteBytes(ZipLocal);
        WriteU16(20); // version needed 2.0
        WriteU16(2);  // flags (maximum compression, matching format-292)
        WriteU16(ZipMethodDeflate);
        WriteU16(0);  // dos time
        WriteU16(0);  // dos date
        WriteU32(crc);
        WriteU32(packedLen);
        WriteU32(sizeLen);
        WriteU16(nameLen);
        WriteU16(0);  // extra len
        WriteBytes(EntryName);
        WriteBytes(packed);

        // Central directory header
        uint cdOffset = (uint)pos;
        WriteBytes(ZipCentral);
        WriteU16(20); // version made by
        WriteU16(20); // version needed
        WriteU16(2);  // flags
        WriteU16(ZipMethodDeflate);
        WriteU16(0);  // time
        WriteU16(0);  // date
        WriteU32(crc);
        WriteU32(packedLen);
        WriteU32(sizeLen);
        WriteU16(nameLen);
        WriteU16(0);  // extra
        WriteU16(0);  // comment
        WriteU16(0);  // disk
        WriteU16(0);  // internal attr
        WriteU32(0x20); // external attr (archive)
        WriteU32(0);  // local header offset
        WriteBytes(EntryName);
        uint cdSize = (uint)pos - cdOffset;

        // End of central directory
        WriteBytes(ZipEnd);
        WriteU16(0);
        WriteU16(0);
        WriteU16(1);
        WriteU16(1);
        WriteU32(cdSize);
        WriteU32(cdOffset);
        WriteU16(0);

        zip = z;
        error = null;
        return true;
    }

    private static bool TryInflateExact(ReadOnlySpan<byte> compressed, int expectedSize, out byte[] result, out string? error)
    {
        result = [];
        byte[]? rentedInput = compressed.IsEmpty ? null : ArrayPool<byte>.Shared.Rent(compressed.Length);
        try
        {
            if (rentedInput is not null)
                compressed.CopyTo(rentedInput);

            using var input = rentedInput is not null
                ? new MemoryStream(rentedInput, 0, compressed.Length, writable: false)
                : new MemoryStream([], writable: false);
            using var deflate = new DeflateStream(input, CompressionMode.Decompress);

            if (expectedSize == 0)
            {
                Span<byte> extraZero = stackalloc byte[1];
                if (deflate.Read(extraZero) != 0)
                {
                    error = "The map list inside the KP file is not as expected: the unpacked size exceeds the zip header.";
                    return false;
                }

                error = null;
                return true;
            }

            // Grow lazily from at most 64 KiB up to expectedSize so forged headers cannot force a 64 MiB LOH allocation.
            const int MaxInitialCapacity = 64 * 1024;
            byte[] buffer = new byte[Math.Min(expectedSize, MaxInitialCapacity)];
            int totalRead = 0;
            while (totalRead < expectedSize)
            {
                if (totalRead == buffer.Length)
                {
                    int nextCapacity = (int)Math.Min((long)expectedSize, (long)buffer.Length * 2);
                    Array.Resize(ref buffer, nextCapacity);
                }

                int n = deflate.Read(buffer, totalRead, buffer.Length - totalRead);
                if (n == 0)
                    break;
                totalRead += n;
            }

            if (totalRead != expectedSize)
            {
                error = "The map list inside the KP file is not as expected: the unpacked size differs from the zip's.";
                return false;
            }

            // Ensure the deflate stream does not expand past expectedSize (guards against deflate bombs).
            Span<byte> extra = stackalloc byte[1];
            if (deflate.Read(extra) != 0)
            {
                error = "The map list inside the KP file is not as expected: the unpacked size exceeds the zip header.";
                return false;
            }

            result = buffer;
            error = null;
            return true;
        }
        catch (InvalidDataException)
        {
            error = "The map list inside the KP file cannot be unpacked: the file is damaged.";
            return false;
        }
        finally
        {
            if (rentedInput is not null)
                ArrayPool<byte>.Shared.Return(rentedInput);
        }
    }

    public static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFF_FFFFu;
        foreach (byte b in data)
            crc = (crc >> 8) ^ Crc32Table[(crc ^ b) & 0xFF];
        return ~crc;
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int bit = 0; bit < 8; bit++)
                c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB8_8320u : (c >> 1);
            table[n] = c;
        }
        return table;
    }

    /// <summary>Decodes Windows-1252 bytes, mapping undefined 0x80..0x9F slots to U+FFFD.</summary>
    public static string DecodeCp1252(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
            return string.Empty;

        if (bytes.Length <= 256)
        {
            Span<char> chars = stackalloc char[bytes.Length];
            DecodeCp1252Into(bytes, chars);
            return new string(chars);
        }

        char[] rented = ArrayPool<char>.Shared.Rent(bytes.Length);
        try
        {
            DecodeCp1252Into(bytes, rented.AsSpan(0, bytes.Length));
            return new string(rented, 0, bytes.Length);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented);
        }
    }

    private static void DecodeCp1252Into(ReadOnlySpan<byte> src, Span<char> dst)
    {
        for (int i = 0; i < src.Length; i++)
        {
            byte b = src[i];
            dst[i] = b is >= 0x80 and <= 0x9F ? Cp1252High[b - 0x80] : (char)b;
        }
    }

    /// <summary>Encodes text as Windows-1252, replacing NUL and unrepresentable characters with '?'.</summary>
    public static byte[] EncodeCp1252(string text, out int replacedCount)
    {
        replacedCount = 0;
        if (string.IsNullOrEmpty(text))
            return [];

        byte[] bytes = new byte[text.Length];
        int written = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            int code = rune.Value;
            if (code == 0)
            {
                bytes[written++] = (byte)'?';
                replacedCount++;
            }
            else if (code <= 0x7F || (code >= 0xA0 && code <= 0xFF))
            {
                bytes[written++] = (byte)code;
            }
            else if (code <= 0xFFFF && code != 0xFFFD && TryFindCp1252High((char)code, out byte highByte))
            {
                bytes[written++] = highByte;
            }
            else
            {
                bytes[written++] = (byte)'?';
                replacedCount++;
            }
        }

        if (written < bytes.Length)
            Array.Resize(ref bytes, written);
        return bytes;
    }

    /// <summary>Returns the exact string produced after encoding as Windows-1252 and decoding back.</summary>
    public static string SanitizeCp1252(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        foreach (char ch in text)
        {
            if ((ch > '\0' && ch <= '\x7F') || (ch >= '\xA0' && ch <= '\xFF'))
                continue;
            if (ch != '\uFFFD' && TryFindCp1252High(ch, out _))
                continue;

            return DecodeCp1252(EncodeCp1252(text, out _));
        }

        return text;
    }

    private static bool TryFindCp1252High(char ch, out byte value)
    {
        for (int i = 0; i < Cp1252High.Length; i++)
        {
            if (Cp1252High[i] == ch)
            {
                value = (byte)(0x80 + i);
                return true;
            }
        }

        value = 0;
        return false;
    }

    /// <summary>Maps WinOLS (DataOrg, ByteWidth) to <see cref="CellType"/>.</summary>
    public static bool TryCellFromKp(int dataOrg, int byteWidth, out CellType cell)
    {
        switch ((dataOrg, byteWidth))
        {
            case (1, 1): cell = CellType.U8; return true;
            case (2, 2): cell = CellType.U16Hi; return true;
            case (3, 2): cell = CellType.U16Lo; return true;
            case (4, 4): cell = CellType.U32Hi; return true;
            case (5, 4): cell = CellType.U32Lo; return true;
            case (6, 4): cell = CellType.F32Hi; return true;
            case (7, 4): cell = CellType.F32Lo; return true;
            default: cell = default; return false;
        }
    }

    /// <summary>Maps <see cref="CellType"/> to WinOLS (DataOrg, ByteWidth).</summary>
    public static bool TryCellToKp(CellType cell, out int dataOrg, out int byteWidth)
    {
        switch (cell)
        {
            case CellType.U8: dataOrg = 1; byteWidth = 1; return true;
            case CellType.U16Hi: dataOrg = 2; byteWidth = 2; return true;
            case CellType.U16Lo: dataOrg = 3; byteWidth = 2; return true;
            case CellType.U32Hi: dataOrg = 4; byteWidth = 4; return true;
            case CellType.U32Lo: dataOrg = 5; byteWidth = 4; return true;
            case CellType.F32Hi: dataOrg = 6; byteWidth = 4; return true;
            case CellType.F32Lo: dataOrg = 7; byteWidth = 4; return true;
            default: dataOrg = 0; byteWidth = 0; return false;
        }
    }

    public static bool FitsBin(uint address, ulong byteSize, uint binSize) =>
        address <= int.MaxValue && address <= binSize && byteSize <= (ulong)binSize - address;

    /// <summary>Equal within 1e-9 tolerance (floored at 1.0 for additive values); non-finite values are never close.</summary>
    public static bool IsClose(double a, double b) =>
        double.IsFinite(a) && double.IsFinite(b) &&
        Math.Abs(a - b) <= 1e-9 * Math.Max(Math.Max(Math.Abs(a), Math.Abs(b)), 1.0);

    /// <summary>Equal within 1e-9 pure relative tolerance (for multiplicative factors); non-finite values are never close.</summary>
    public static bool IsCloseRelative(double a, double b) =>
        double.IsFinite(a) && double.IsFinite(b) &&
        Math.Abs(a - b) <= 1e-9 * Math.Max(Math.Abs(a), Math.Abs(b));
}
