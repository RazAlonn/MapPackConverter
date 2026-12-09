using System.Globalization;
using System.Text;
using MapPackCore.Xdf;

namespace MapPackCore.A2l;

internal enum A2lTokenKind : byte
{
    Word,
    String,
}

internal readonly ref struct A2lToken
{
    public A2lTokenKind Kind { get; }
    public ReadOnlySpan<byte> Raw { get; }
    public int Offset { get; }
    public int Line { get; }
    public bool HasEscapes { get; }

    public A2lToken(A2lTokenKind kind, ReadOnlySpan<byte> raw, int offset, int line, bool hasEscapes = false)
    {
        Kind = kind;
        Raw = raw;
        Offset = offset;
        Line = line;
        HasEscapes = hasEscapes;
    }

    public bool IsWord(ReadOnlySpan<byte> expected) =>
        Kind == A2lTokenKind.Word && Raw.SequenceEqual(expected);

    public string DecodeText()
    {
        if (Raw.IsEmpty)
            return string.Empty;

        if (Kind == A2lTokenKind.String && HasEscapes)
            return DecodeEscapedString(Raw);

        if (IsPureAscii(Raw))
            return Encoding.ASCII.GetString(Raw);

        return TextEncoding.DecodeUtf8OrCp1252(Raw, stripBom: false);
    }

    private static string DecodeEscapedString(ReadOnlySpan<byte> raw)
    {
        byte[]? rented = raw.Length > 512 ? new byte[raw.Length] : null;
        Span<byte> buf = rented is not null ? rented : stackalloc byte[raw.Length];
        int outLen = 0;

        for (int i = 0; i < raw.Length; i++)
        {
            byte b = raw[i];
            if (b == (byte)'\\' && i + 1 < raw.Length && (raw[i + 1] == (byte)'"' || raw[i + 1] == (byte)'\\'))
            {
                buf[outLen++] = raw[i + 1];
                i++;
            }
            else if (b == (byte)'"' && i + 1 < raw.Length && raw[i + 1] == (byte)'"')
            {
                buf[outLen++] = (byte)'"';
                i++;
            }
            else
            {
                buf[outLen++] = b;
            }
        }

        ReadOnlySpan<byte> unescaped = buf[..outLen];
        return IsPureAscii(unescaped)
            ? Encoding.ASCII.GetString(unescaped)
            : TextEncoding.DecodeUtf8OrCp1252(unescaped, stripBom: false);
    }

    private static bool IsPureAscii(ReadOnlySpan<byte> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i] >= 0x80)
                return false;
        }

        return true;
    }
}

/// <summary>Streaming byte lexer for ASAP2 (.a2l) files.</summary>
internal ref struct A2lLexer
{
    public const int MaxNestingDepth = 32;

    private readonly ReadOnlySpan<byte> _bytes;
    private int _pos;
    private int _line;
    private string? _error;

    public A2lLexer(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            bytes = bytes[3..];

        _bytes = bytes;
        _pos = 0;
        _line = 1;
        _error = null;
    }

    public readonly int Line => _line;
    public readonly bool HasError => _error is not null;
    public readonly string? Error => _error;

    public void SetError(string error)
    {
        _error ??= error;
    }

    public bool TryNext(out A2lToken token)
    {
        if (_error is not null)
        {
            token = default;
            return false;
        }

        ReadOnlySpan<byte> bytes = _bytes;
        int len = bytes.Length;

        while (_pos < len)
        {
            byte b = bytes[_pos];

            if (b == (byte)'\n')
            {
                _line++;
                _pos++;
                continue;
            }

            if (IsWhitespace(b))
            {
                _pos++;
                continue;
            }

            // Block comment /* ... */
            if (b == (byte)'/' && _pos + 1 < len && bytes[_pos + 1] == (byte)'*')
            {
                int startLine = _line;
                _pos += 2;
                bool closed = false;
                while (_pos < len)
                {
                    byte c = bytes[_pos];
                    if (c == (byte)'\n')
                    {
                        _line++;
                        _pos++;
                    }
                    else if (c == (byte)'*' && _pos + 1 < len && bytes[_pos + 1] == (byte)'/')
                    {
                        _pos += 2;
                        closed = true;
                        break;
                    }
                    else
                    {
                        _pos++;
                    }
                }

                if (!closed)
                {
                    _error = $"comment from line {startLine} never ends";
                    token = default;
                    return false;
                }

                continue;
            }

            // Line comment // ...
            if (b == (byte)'/' && _pos + 1 < len && bytes[_pos + 1] == (byte)'/')
            {
                _pos += 2;
                while (_pos < len)
                {
                    byte c = bytes[_pos++];
                    if (c == (byte)'\n')
                    {
                        _line++;
                        break;
                    }
                }

                continue;
            }

            // Quoted string "..." with \" , \\ , and "" escapes
            if (b == (byte)'"')
            {
                int startLine = _line;
                _pos++;
                int contentStart = _pos;
                bool hasEscapes = false;

                while (_pos < len)
                {
                    byte c = bytes[_pos];
                    if (c == (byte)'\\')
                    {
                        if (_pos + 1 < len && (bytes[_pos + 1] == (byte)'"' || bytes[_pos + 1] == (byte)'\\'))
                        {
                            hasEscapes = true;
                            _pos += 2;
                        }
                        else
                        {
                            _pos++;
                        }
                    }
                    else if (c == (byte)'"')
                    {
                        if (_pos + 1 < len && bytes[_pos + 1] == (byte)'"')
                        {
                            hasEscapes = true;
                            _pos += 2;
                        }
                        else
                        {
                            int contentEnd = _pos;
                            _pos++;
                            token = new A2lToken(
                                A2lTokenKind.String,
                                bytes[contentStart..contentEnd],
                                contentStart,
                                startLine,
                                hasEscapes);
                            return true;
                        }
                    }
                    else
                    {
                        if (c == (byte)'\n')
                            _line++;
                        _pos++;
                    }
                }

                _error = $"string from line {startLine} never ends";
                token = default;
                return false;
            }

            // Word token (ends at whitespace, quote, or glued comment /* or //)
            int wordStart = _pos;
            int wordLine = _line;
            _pos++;
            while (_pos < len)
            {
                byte c = bytes[_pos];
                if (IsWhitespace(c) || c == (byte)'"')
                    break;
                if (c == (byte)'/' && _pos + 1 < len && (bytes[_pos + 1] == (byte)'*' || bytes[_pos + 1] == (byte)'/'))
                    break;
                _pos++;
            }

            token = new A2lToken(A2lTokenKind.Word, bytes[wordStart.._pos], wordStart, wordLine);
            return true;
        }

        token = default;
        return false;
    }

    public bool TryPeek(out A2lToken token)
    {
        A2lLexer copy = this;
        bool ok = copy.TryNext(out token);
        if (!ok && copy.HasError)
            _error ??= copy.Error;
        return ok;
    }

    /// <summary>
    /// Skips the body of an already-opened <c>/begin &lt;openKind&gt;</c> block through its matching
    /// <c>/end &lt;openKind&gt;</c>, verifying balanced nested blocks and the nesting depth limit without allocating.
    /// </summary>
    public bool SkipBlock(ReadOnlySpan<byte> openKind, int openLine, int currentDepth)
    {
        if (currentDepth > MaxNestingDepth)
        {
            _error = $"line {openLine}: more than {MaxNestingDepth} blocks inside each other";
            return false;
        }

        Span<int> offsets = stackalloc int[MaxNestingDepth];
        Span<int> lengths = stackalloc int[MaxNestingDepth];
        Span<int> lines = stackalloc int[MaxNestingDepth];
        int nestedCount = 0;

        while (TryNext(out A2lToken tok))
        {
            if (tok.Kind != A2lTokenKind.Word)
                continue;

            if (tok.Raw.SequenceEqual("/begin"u8))
            {
                if (!TryNext(out A2lToken kindTok) || kindTok.Kind != A2lTokenKind.Word)
                {
                    if (!HasError)
                        _error = $"line {tok.Line}: /begin without a block name";
                    return false;
                }

                if (currentDepth + nestedCount + 1 > MaxNestingDepth)
                {
                    _error = $"line {tok.Line}: more than {MaxNestingDepth} blocks inside each other";
                    return false;
                }

                offsets[nestedCount] = kindTok.Offset;
                lengths[nestedCount] = kindTok.Raw.Length;
                lines[nestedCount] = tok.Line;
                nestedCount++;
            }
            else if (tok.Raw.SequenceEqual("/end"u8))
            {
                if (!TryNext(out A2lToken kindTok) || kindTok.Kind != A2lTokenKind.Word)
                {
                    if (!HasError)
                        _error = $"line {tok.Line}: /end without a block name";
                    return false;
                }

                if (nestedCount == 0)
                {
                    if (!kindTok.Raw.SequenceEqual(openKind))
                    {
                        _error = $"line {tok.Line}: /end {kindTok.DecodeText()} closes /begin {DecodeRawAscii(openKind)} of line {openLine}";
                        return false;
                    }

                    return true;
                }

                nestedCount--;
                ReadOnlySpan<byte> expected = _bytes.Slice(offsets[nestedCount], lengths[nestedCount]);
                if (!kindTok.Raw.SequenceEqual(expected))
                {
                    _error = $"line {tok.Line}: /end {kindTok.DecodeText()} closes /begin {DecodeRawAscii(expected)} of line {lines[nestedCount]}";
                    return false;
                }
            }
        }

        if (!HasError)
        {
            if (nestedCount > 0)
            {
                ReadOnlySpan<byte> inner = _bytes.Slice(offsets[nestedCount - 1], lengths[nestedCount - 1]);
                int innerLine = lines[nestedCount - 1];
                ReadOnlySpan<byte> holder = nestedCount >= 2
                    ? _bytes.Slice(offsets[nestedCount - 2], lengths[nestedCount - 2])
                    : openKind;
                int holderLine = nestedCount >= 2 ? lines[nestedCount - 2] : openLine;
                _error = $"/begin {DecodeRawAscii(inner)} of line {innerLine} never closed (inside {DecodeRawAscii(holder)} of line {holderLine})";
            }
            else
            {
                _error = $"/begin {DecodeRawAscii(openKind)} of line {openLine} never closed";
            }
        }

        return false;
    }

    private static bool IsWhitespace(byte b) =>
        b == (byte)' ' || b == (byte)'\t' || b == (byte)'\r' || b == (byte)'\n' || b == (byte)'\f' || b == (byte)'\v';

    private static string DecodeRawAscii(ReadOnlySpan<byte> raw) =>
        TextEncoding.DecodeUtf8OrCp1252(raw, stripBom: false);
}

internal static class A2lNumbers
{
    private const NumberStyles FloatStyle =
        NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;

    /// <summary>Parses an unsigned 32-bit A2L integer (hex with 0x/0X or decimal; rejects signs).</summary>
    public static bool TryParseUInt32(ReadOnlySpan<byte> raw, out uint value)
    {
        value = 0;
        if (raw.IsEmpty)
            return false;

        if (HasHexPrefix(raw))
        {
            ReadOnlySpan<byte> hex = raw[2..];
            if (hex.IsEmpty || !AllHexDigits(hex))
                return false;
            return uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        }

        if (!AllDecimalDigits(raw))
            return false;

        return uint.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Parses an unsigned 64-bit A2L integer (hex with 0x/0X or decimal; rejects signs).</summary>
    public static bool TryParseUInt64(ReadOnlySpan<byte> raw, out ulong value)
    {
        value = 0;
        if (raw.IsEmpty)
            return false;

        if (HasHexPrefix(raw))
        {
            ReadOnlySpan<byte> hex = raw[2..];
            if (hex.IsEmpty || !AllHexDigits(hex))
                return false;
            return ulong.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        }

        if (!AllDecimalDigits(raw))
            return false;

        return ulong.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Parses a signed 32-bit A2L integer (hex or decimal, at most one leading sign).</summary>
    public static bool TryParseInt32(ReadOnlySpan<byte> raw, out int value)
    {
        value = 0;
        if (!TryParseInt64(raw, out long v) || v < int.MinValue || v > int.MaxValue)
            return false;
        value = (int)v;
        return true;
    }

    /// <summary>Parses a signed 64-bit A2L integer (hex or decimal, at most one leading sign).</summary>
    public static bool TryParseInt64(ReadOnlySpan<byte> raw, out long value)
    {
        value = 0;
        if (raw.IsEmpty)
            return false;

        bool negative = false;
        ReadOnlySpan<byte> body = raw;
        if (body[0] == (byte)'-')
        {
            negative = true;
            body = body[1..];
        }
        else if (body[0] == (byte)'+')
        {
            body = body[1..];
        }

        if (body.IsEmpty)
            return false;

        ulong mag;
        if (HasHexPrefix(body))
        {
            ReadOnlySpan<byte> hex = body[2..];
            if (hex.IsEmpty || !AllHexDigits(hex))
                return false;
            if (!ulong.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out mag))
                return false;
        }
        else
        {
            if (!AllDecimalDigits(body))
                return false;
            if (!ulong.TryParse(body, NumberStyles.None, CultureInfo.InvariantCulture, out mag))
                return false;
        }

        if (negative)
        {
            const ulong maxNegativeMag = (ulong)long.MaxValue + 1UL;
            if (mag > maxNegativeMag)
                return false;
            value = mag == maxNegativeMag ? long.MinValue : -(long)mag;
            return true;
        }

        if (mag > (ulong)long.MaxValue)
            return false;

        value = (long)mag;
        return true;
    }

    /// <summary>Parses a finite A2L floating-point number or hex integer literal (rejects NaN and Infinity).</summary>
    public static bool TryParseDouble(ReadOnlySpan<byte> raw, out double value)
    {
        value = 0;
        if (raw.IsEmpty)
            return false;

        // Guard against leading/trailing whitespace or non-numeric words like "NaN"/"Infinity"
        byte first = raw[0];
        if (!((first >= (byte)'0' && first <= (byte)'9') || first == (byte)'-' || first == (byte)'+' || first == (byte)'.'))
            return false;

        bool negative = first == (byte)'-';
        ReadOnlySpan<byte> body = (first == (byte)'-' || first == (byte)'+') ? raw[1..] : raw;
        if (HasHexPrefix(body))
        {
            ReadOnlySpan<byte> hex = body[2..];
            if (hex.IsEmpty || !AllHexDigits(hex))
                return false;

            double mag;
            if (ulong.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong u))
            {
                mag = u;
            }
            else
            {
                mag = 0;
                for (int i = 0; i < hex.Length; i++)
                {
                    byte b = hex[i];
                    int digit = b <= (byte)'9'
                        ? b - (byte)'0'
                        : (b <= (byte)'F' ? b - (byte)'A' + 10 : b - (byte)'a' + 10);
                    mag = mag * 16.0 + digit;
                }

                if (!double.IsFinite(mag))
                    return false;
            }

            value = negative && mag != 0.0 ? -mag : mag;
            return true;
        }

        if (!double.TryParse(raw, FloatStyle, CultureInfo.InvariantCulture, out value))
            return false;

        return double.IsFinite(value);
    }

    public static bool LooksLikeNumber(ReadOnlySpan<byte> raw) =>
        TryParseDouble(raw, out _) || TryParseUInt32(raw, out _);

    private static bool HasHexPrefix(ReadOnlySpan<byte> span) =>
        span.Length >= 2 && span[0] == (byte)'0' && (span[1] == (byte)'x' || span[1] == (byte)'X');

    private static bool AllDecimalDigits(ReadOnlySpan<byte> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            byte b = span[i];
            if (b < (byte)'0' || b > (byte)'9')
                return false;
        }

        return true;
    }

    private static bool AllHexDigits(ReadOnlySpan<byte> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            byte b = span[i];
            bool ok = (b >= (byte)'0' && b <= (byte)'9')
                || (b >= (byte)'a' && b <= (byte)'f')
                || (b >= (byte)'A' && b <= (byte)'F');
            if (!ok)
                return false;
        }

        return true;
    }
}
