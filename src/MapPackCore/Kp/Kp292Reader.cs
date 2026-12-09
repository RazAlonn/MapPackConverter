namespace MapPackCore.Kp;

/// <summary>
/// Container validator for format-292 .kp map packs.
/// Validates the format-292 header, end tag, and end sentinel, then delegates
/// map-list and folder decoding to <see cref="KpBinaryReader"/>.
/// </summary>
internal static class Kp292Reader
{
    private const int HeaderFixedEnd = 0x60;
    private const int HeaderBodyLen = 565;
    private const int MaxHeaderStringBytes = 65_536;

    private static ReadOnlySpan<byte> EndTag => [0, 0, 0, 0, 0x99, 0x78, 0x00, 0x42, 0x02, 0x00, 0x00, 0x00];
    private static ReadOnlySpan<byte> EndSentinel => [0x33, 0x88, 0x72, 0x98];

    public static ReadResult Read(ReadOnlySpan<byte> file, int? binLength, ReadOnlySpan<byte> binBytes = default)
    {
        if (file.Length < HeaderFixedEnd)
            return ReadResult.Fail("This is not a WinOLS map pack (KP) file.");

        var c = new BinCursor(file, HeaderFixedEnd);
        if (!c.TrySkipNullTerminatedString(MaxHeaderStringBytes) || // filename
            !c.TrySkipNullTerminatedString(MaxHeaderStringBytes))   // version string
        {
            return ReadResult.Fail("This is not a WinOLS map pack (KP) file.");
        }

        // Standard packs place EndOffset + EndTag right after a 565-byte header body;
        // fall back to scanning forward when non-empty project metadata widens the header.
        uint endOffset;
        if (c.Remaining >= HeaderBodyLen + 4 + EndTag.Length &&
            file.Slice(c.Position + HeaderBodyLen + 4, EndTag.Length).SequenceEqual(EndTag))
        {
            c.TrySkip(HeaderBodyLen);
            c.TryReadU32(out endOffset);
            c.TrySkip(EndTag.Length);
        }
        else
        {
            if (c.Remaining < 4 + EndTag.Length)
                return ReadResult.Fail("The map list inside the KP file is not as expected: format-292 end tag not found after the header.");

            int rel = file.Slice(c.Position + 4).IndexOf(EndTag);
            if (rel < 0)
                return ReadResult.Fail("The map list inside the KP file is not as expected: format-292 end tag not found after the header.");

            c.TrySkip(rel);
            c.TryReadU32(out endOffset);
            c.TrySkip(EndTag.Length);
        }

        if (endOffset > (uint)(file.Length - EndSentinel.Length) ||
            !file.Slice((int)endOffset, EndSentinel.Length).SequenceEqual(EndSentinel))
        {
            return ReadResult.Fail("The map list inside the KP file is not as expected: missing format-292 end sentinel at end offset.");
        }

        if ((long)endOffset + EndSentinel.Length != file.Length)
            return ReadResult.Fail("The map list inside the KP file is not as expected: format-292 end offset is not the end of the file.");

        // Advance past project name/version metadata blocks and PackMark.
        if (!c.TrySkipNullTerminatedString(MaxHeaderStringBytes) || !c.TrySkip(20) || // project name + metadata tag(16) + pad(4)
            !c.TrySkipNullTerminatedString(MaxHeaderStringBytes) || !c.TrySkip(20))   // project version + metadata tag(16) + pad(4)
        {
            return ReadResult.Fail("The map list ends too early before the zip header.");
        }

        if (!c.TryReadSlice(4, out var mark) || !mark.SequenceEqual(KpContainer.PackMark))
            return ReadResult.Fail("The map list inside the KP file was not found.");

        if (c.Position > (int)endOffset)
            return ReadResult.Fail("The map list inside the KP file is not as expected: map list starts past end offset.");

        return KpBinaryReader.ReadAfterPackMark(file[..(int)endOffset], c.Position, KpContainer.Version292, binLength, binBytes);
    }
}
