using System.Text;

namespace MapPackCore.A2l;

/// <summary>
/// Streaming recursive-descent parser for ASAP2 (.a2l) files.
/// Skips unused blocks (A2ML, IF_DATA, MEASUREMENT, etc.) directly in the lexer without allocating AST nodes.
/// </summary>
internal static class A2lParser
{
    private const uint MaxTableEntries = 1_000_000;

    public static A2lParseResult Parse(ReadOnlySpan<byte> a2lBytes)
    {
        var lexer = new A2lLexer(a2lBytes);
        A2lDocument? document = null;

        while (lexer.TryNext(out A2lToken tok))
        {
            if (tok.IsWord("/begin"u8))
            {
                if (!lexer.TryNext(out A2lToken kindTok) || kindTok.Kind != A2lTokenKind.Word)
                    return Fail(ref lexer, $"line {tok.Line}: /begin without a block name");

                if (kindTok.Raw.SequenceEqual("PROJECT"u8))
                {
                    if (document is not null)
                        return A2lParseResult.Fail($"line {tok.Line}: more than one PROJECT block");

                    document = ParseProject(ref lexer, tok.Line);
                    if (document is null)
                        return A2lParseResult.Fail(lexer.Error ?? $"line {tok.Line}: failed to parse PROJECT");
                }
                else
                {
                    if (!lexer.SkipBlock(kindTok.Raw, tok.Line, currentDepth: 1))
                        return A2lParseResult.Fail(lexer.Error ?? $"line {tok.Line}: failed to skip block");
                }
            }
            else if (tok.IsWord("/end"u8))
            {
                if (!lexer.TryNext(out A2lToken kindTok) || kindTok.Kind != A2lTokenKind.Word)
                    return Fail(ref lexer, $"line {tok.Line}: /end without a block name");

                return A2lParseResult.Fail($"line {tok.Line}: /end {kindTok.DecodeText()} without /begin");
            }
            // Top-level header tokens such as ASAP2_VERSION 1 61 or A2ML_VERSION 1 31 are skipped cleanly.
        }

        if (lexer.HasError)
            return A2lParseResult.Fail(lexer.Error!);

        if (document is null)
            return A2lParseResult.Fail("A2L file contains no PROJECT block");

        return A2lParseResult.Ok(document);
    }

    private static A2lDocument? ParseProject(ref A2lLexer lexer, int startLine)
    {
        if (!ReadWord(ref lexer, "PROJECT", startLine, "project name", out _))
            return null;
        if (!ReadString(ref lexer, "PROJECT", startLine, "project description", out _))
            return null;

        A2lDocument? doc = null;

        while (lexer.TryNext(out A2lToken tok))
        {
            if (tok.IsWord("/end"u8))
            {
                if (!ExpectEnd(ref lexer, tok.Line, "PROJECT"u8, startLine))
                    return null;

                if (doc is null)
                {
                    lexer.SetError($"line {startLine}: no MODULE in PROJECT");
                    return null;
                }

                return doc;
            }

            if (tok.IsWord("/begin"u8))
            {
                if (!lexer.TryNext(out A2lToken kindTok) || kindTok.Kind != A2lTokenKind.Word)
                {
                    lexer.SetError($"line {tok.Line}: /begin without a block name");
                    return null;
                }

                if (kindTok.Raw.SequenceEqual("MODULE"u8))
                {
                    if (doc is not null)
                    {
                        lexer.SetError($"line {tok.Line}: more than one MODULE in PROJECT");
                        return null;
                    }

                    doc = ParseModule(ref lexer, tok.Line);
                    if (doc is null)
                        return null;
                }
                else
                {
                    if (!lexer.SkipBlock(kindTok.Raw, tok.Line, currentDepth: 2))
                        return null;
                }
            }
        }

        if (!lexer.HasError)
            lexer.SetError($"/begin PROJECT of line {startLine} never closed");
        return null;
    }

    private static A2lDocument? ParseModule(ref A2lLexer lexer, int startLine)
    {
        if (!ReadWord(ref lexer, "MODULE", startLine, "module name", out _))
            return null;
        if (!ReadString(ref lexer, "MODULE", startLine, "module description", out _))
            return null;

        bool seenModCommon = false;
        bool isBigEndian = false;
        bool hasExplicitByteOrder = false;
        A2lAlignment alignment = A2lAlignment.Default;
        string? defaultDepositMode = null;

        bool seenModPar = false;
        uint? epkAddress = null;
        string? epk = null;
        long ecuCalibrationOffset = 0;
        var segments = new List<A2lMemorySegment>();

        var characteristics = new List<A2lCharacteristic>();
        var characteristicsByName = new Dictionary<string, A2lCharacteristic>(StringComparer.Ordinal);
        var axisPts = new Dictionary<string, A2lAxisPts>(StringComparer.Ordinal);
        var recordLayouts = new Dictionary<string, A2lRecordLayout>(StringComparer.Ordinal);
        var compuMethods = new Dictionary<string, A2lCompuMethod>(StringComparer.Ordinal);
        var compuTabs = new Dictionary<string, A2lCompuTab>(StringComparer.Ordinal);
        var compuVTabs = new Dictionary<string, A2lCompuVTab>(StringComparer.Ordinal);
        var compuVTabRanges = new Dictionary<string, A2lCompuVTabRange>(StringComparer.Ordinal);
        var functions = new List<A2lFunction>();
        var groups = new List<A2lGroup>();

        while (lexer.TryNext(out A2lToken tok))
        {
            if (tok.IsWord("/end"u8))
            {
                if (!ExpectEnd(ref lexer, tok.Line, "MODULE"u8, startLine))
                    return null;

                foreach (A2lCharacteristic ch in characteristics)
                {
                    if (axisPts.ContainsKey(ch.Name))
                    {
                        lexer.SetError($"line {ch.Line}: name {ch.Name} used by both CHARACTERISTIC and AXIS_PTS");
                        return null;
                    }
                }

                return new A2lDocument
                {
                    IsBigEndian = isBigEndian,
                    HasExplicitByteOrder = hasExplicitByteOrder,
                    Alignment = alignment,
                    DefaultDepositMode = defaultDepositMode,
                    EcuCalibrationOffset = ecuCalibrationOffset,
                    EpkAddress = epkAddress,
                    Epk = epk,
                    Segments = segments,
                    Characteristics = characteristics,
                    AxisPts = axisPts,
                    RecordLayouts = recordLayouts,
                    CompuMethods = compuMethods,
                    CompuTabs = compuTabs,
                    CompuVTabs = compuVTabs,
                    CompuVTabRanges = compuVTabRanges,
                    Functions = functions,
                    Groups = groups,
                };
            }

            if (!tok.IsWord("/begin"u8))
                continue;

            if (!lexer.TryNext(out A2lToken kindTok) || kindTok.Kind != A2lTokenKind.Word)
            {
                lexer.SetError($"line {tok.Line}: /begin without a block name");
                return null;
            }

            ReadOnlySpan<byte> kind = kindTok.Raw;

            if (kind.SequenceEqual("CHARACTERISTIC"u8))
            {
                A2lCharacteristic? ch = ParseCharacteristic(ref lexer, tok.Line);
                if (ch is null)
                    return null;
                if (characteristicsByName.TryGetValue(ch.Name, out A2lCharacteristic? existing))
                {
                    if (!existing.ContentEquals(ch))
                    {
                        lexer.SetError($"line {tok.Line}: CHARACTERISTIC {ch.Name} defined twice, differently");
                        return null;
                    }
                }
                else
                {
                    characteristicsByName.Add(ch.Name, ch);
                    characteristics.Add(ch);
                }
            }
            else if (kind.SequenceEqual("AXIS_PTS"u8))
            {
                A2lAxisPts? ap = ParseAxisPts(ref lexer, tok.Line);
                if (ap is null)
                    return null;
                if (axisPts.TryGetValue(ap.Name, out A2lAxisPts? existing))
                {
                    if (!existing.ContentEquals(ap))
                    {
                        lexer.SetError($"line {tok.Line}: AXIS_PTS {ap.Name} defined twice, differently");
                        return null;
                    }
                }
                else
                {
                    axisPts.Add(ap.Name, ap);
                }
            }
            else if (kind.SequenceEqual("RECORD_LAYOUT"u8))
            {
                A2lRecordLayout? rl = ParseRecordLayout(ref lexer, tok.Line);
                if (rl is null)
                    return null;
                if (recordLayouts.TryGetValue(rl.Name, out A2lRecordLayout? existing))
                {
                    if (!existing.ContentEquals(rl))
                    {
                        lexer.SetError($"line {tok.Line}: RECORD_LAYOUT {rl.Name} defined twice, differently");
                        return null;
                    }
                }
                else
                {
                    recordLayouts.Add(rl.Name, rl);
                }
            }
            else if (kind.SequenceEqual("COMPU_METHOD"u8))
            {
                A2lCompuMethod? cm = ParseCompuMethod(ref lexer, tok.Line);
                if (cm is null)
                    return null;
                if (compuMethods.TryGetValue(cm.Name, out A2lCompuMethod? existing))
                {
                    if (!existing.ContentEquals(cm))
                    {
                        lexer.SetError($"line {tok.Line}: COMPU_METHOD {cm.Name} defined twice, differently");
                        return null;
                    }
                }
                else
                {
                    compuMethods.Add(cm.Name, cm);
                }
            }
            else if (kind.SequenceEqual("COMPU_TAB"u8))
            {
                A2lCompuTab? tab = ParseCompuTab(ref lexer, tok.Line);
                if (tab is null)
                    return null;
                if (compuTabs.TryGetValue(tab.Name, out A2lCompuTab? existing))
                {
                    if (!existing.ContentEquals(tab))
                    {
                        lexer.SetError($"line {tok.Line}: COMPU_TAB {tab.Name} defined twice, differently");
                        return null;
                    }
                }
                else
                {
                    compuTabs.Add(tab.Name, tab);
                }
            }
            else if (kind.SequenceEqual("COMPU_VTAB"u8))
            {
                A2lCompuVTab? vtab = ParseCompuVTab(ref lexer, tok.Line);
                if (vtab is null)
                    return null;
                if (compuVTabs.TryGetValue(vtab.Name, out A2lCompuVTab? existing))
                {
                    if (!existing.ContentEquals(vtab))
                    {
                        lexer.SetError($"line {tok.Line}: COMPU_VTAB {vtab.Name} defined twice, differently");
                        return null;
                    }
                }
                else
                {
                    compuVTabs.Add(vtab.Name, vtab);
                }
            }
            else if (kind.SequenceEqual("COMPU_VTAB_RANGE"u8))
            {
                A2lCompuVTabRange? range = ParseCompuVTabRange(ref lexer, tok.Line);
                if (range is null)
                    return null;
                if (compuVTabRanges.TryGetValue(range.Name, out A2lCompuVTabRange? existing))
                {
                    if (!existing.ContentEquals(range))
                    {
                        lexer.SetError($"line {tok.Line}: COMPU_VTAB_RANGE {range.Name} defined twice, differently");
                        return null;
                    }
                }
                else
                {
                    compuVTabRanges.Add(range.Name, range);
                }
            }
            else if (kind.SequenceEqual("FUNCTION"u8))
            {
                A2lFunction? fn = ParseFunction(ref lexer, tok.Line);
                if (fn is null)
                    return null;
                functions.Add(fn);
            }
            else if (kind.SequenceEqual("GROUP"u8))
            {
                A2lGroup? grp = ParseGroup(ref lexer, tok.Line);
                if (grp is null)
                    return null;
                groups.Add(grp);
            }
            else if (kind.SequenceEqual("MOD_COMMON"u8))
            {
                if (seenModCommon)
                {
                    lexer.SetError($"line {tok.Line}: more than one MOD_COMMON in MODULE");
                    return null;
                }

                seenModCommon = true;
                if (!ParseModCommon(ref lexer, tok.Line, out isBigEndian, out hasExplicitByteOrder, out alignment, out defaultDepositMode))
                    return null;
            }
            else if (kind.SequenceEqual("MOD_PAR"u8))
            {
                if (seenModPar)
                {
                    lexer.SetError($"line {tok.Line}: more than one MOD_PAR in MODULE");
                    return null;
                }

                seenModPar = true;
                if (!ParseModPar(ref lexer, tok.Line, out epkAddress, out epk, out ecuCalibrationOffset, segments))
                    return null;
            }
            else
            {
                if (!lexer.SkipBlock(kind, tok.Line, currentDepth: 3))
                    return null;
            }
        }

        if (!lexer.HasError)
            lexer.SetError($"/begin MODULE of line {startLine} never closed (inside PROJECT)");
        return null;
    }

    private static bool ParseModCommon(
        ref A2lLexer lexer,
        int startLine,
        out bool isBigEndian,
        out bool hasExplicitByteOrder,
        out A2lAlignment alignment,
        out string? defaultDepositMode)
    {
        isBigEndian = false;
        hasExplicitByteOrder = false;
        alignment = A2lAlignment.Default;
        defaultDepositMode = null;

        if (!ReadString(ref lexer, "MOD_COMMON", startLine, "comment", out _))
            return false;

        bool? bigEndian = null;
        string? depositMode = null;
        uint? alignByte = null;
        uint? alignWord = null;
        uint? alignLong = null;
        uint? alignFloat32 = null;
        uint? alignFloat64 = null;
        uint? alignInt64 = null;
        uint? alignFloat16 = null;

        while (lexer.TryNext(out A2lToken tok))
        {
            if (tok.IsWord("/end"u8))
            {
                if (!ExpectEnd(ref lexer, tok.Line, "MOD_COMMON"u8, startLine))
                    return false;

                isBigEndian = bigEndian ?? false;
                hasExplicitByteOrder = bigEndian.HasValue;
                defaultDepositMode = depositMode;
                alignment = new A2lAlignment(
                    Byte: alignByte ?? 1,
                    Word: alignWord ?? 2,
                    Long: alignLong ?? 4,
                    Float32: alignFloat32 ?? 4,
                    Float64: alignFloat64 ?? 8,
                    Int64: alignInt64 ?? 8,
                    Float16: alignFloat16 ?? 2);

                if (alignment.Byte == 0 || alignment.Word == 0 || alignment.Long == 0
                    || alignment.Float32 == 0 || alignment.Float64 == 0 || alignment.Int64 == 0 || alignment.Float16 == 0)
                {
                    lexer.SetError($"line {startLine}: MOD_COMMON alignment cannot be 0");
                    return false;
                }

                return true;
            }

            if (tok.IsWord("/begin"u8))
            {
                if (!lexer.TryNext(out A2lToken subTok) || subTok.Kind != A2lTokenKind.Word)
                {
                    lexer.SetError($"line {tok.Line}: /begin without a block name");
                    return false;
                }

                lexer.SetError($"line {tok.Line}: MOD_COMMON: block {subTok.DecodeText()} not supported");
                return false;
            }

            if (tok.Kind != A2lTokenKind.Word)
            {
                lexer.SetError($"line {tok.Line}: expected MOD_COMMON keyword, found a string");
                return false;
            }

            ReadOnlySpan<byte> kw = tok.Raw;
            if (kw.SequenceEqual("BYTE_ORDER"u8))
            {
                if (!ReadByteOrder(ref lexer, "MOD_COMMON", tok.Line, out bool be))
                    return false;
                if (!SetOnce(ref lexer, ref bigEndian, be, "BYTE_ORDER", tok.Line))
                    return false;
            }
            else if (kw.SequenceEqual("ALIGNMENT_BYTE"u8))
            {
                if (!ReadUInt32(ref lexer, "MOD_COMMON", tok.Line, "alignment", out uint v)
                    || !SetOnce(ref lexer, ref alignByte, v, "ALIGNMENT_BYTE", tok.Line))
                    return false;
            }
            else if (kw.SequenceEqual("ALIGNMENT_WORD"u8))
            {
                if (!ReadUInt32(ref lexer, "MOD_COMMON", tok.Line, "alignment", out uint v)
                    || !SetOnce(ref lexer, ref alignWord, v, "ALIGNMENT_WORD", tok.Line))
                    return false;
            }
            else if (kw.SequenceEqual("ALIGNMENT_LONG"u8))
            {
                if (!ReadUInt32(ref lexer, "MOD_COMMON", tok.Line, "alignment", out uint v)
                    || !SetOnce(ref lexer, ref alignLong, v, "ALIGNMENT_LONG", tok.Line))
                    return false;
            }
            else if (kw.SequenceEqual("ALIGNMENT_FLOAT32_IEEE"u8))
            {
                if (!ReadUInt32(ref lexer, "MOD_COMMON", tok.Line, "alignment", out uint v)
                    || !SetOnce(ref lexer, ref alignFloat32, v, "ALIGNMENT_FLOAT32_IEEE", tok.Line))
                    return false;
            }
            else if (kw.SequenceEqual("ALIGNMENT_FLOAT64_IEEE"u8))
            {
                if (!ReadUInt32(ref lexer, "MOD_COMMON", tok.Line, "alignment", out uint v)
                    || !SetOnce(ref lexer, ref alignFloat64, v, "ALIGNMENT_FLOAT64_IEEE", tok.Line))
                    return false;
            }
            else if (kw.SequenceEqual("ALIGNMENT_INT64"u8))
            {
                if (!ReadUInt32(ref lexer, "MOD_COMMON", tok.Line, "alignment", out uint v)
                    || !SetOnce(ref lexer, ref alignInt64, v, "ALIGNMENT_INT64", tok.Line))
                    return false;
            }
            else if (kw.SequenceEqual("ALIGNMENT_FLOAT16_IEEE"u8))
            {
                if (!ReadUInt32(ref lexer, "MOD_COMMON", tok.Line, "alignment", out uint v)
                    || !SetOnce(ref lexer, ref alignFloat16, v, "ALIGNMENT_FLOAT16_IEEE", tok.Line))
                    return false;
            }
            else if (kw.SequenceEqual("DATA_SIZE"u8))
            {
                if (!ReadUInt32(ref lexer, "MOD_COMMON", tok.Line, "data size", out _))
                    return false;
            }
            else if (kw.SequenceEqual("DEPOSIT"u8))
            {
                if (!ReadWord(ref lexer, "MOD_COMMON", tok.Line, "deposit", out string dep))
                    return false;
                if (dep != "ABSOLUTE" && dep != "DIFFERENCE")
                {
                    lexer.SetError($"line {tok.Line}: MOD_COMMON: unsupported DEPOSIT {dep}");
                    return false;
                }

                if (!SetOnceRef(ref lexer, ref depositMode, dep, "DEPOSIT", tok.Line))
                    return false;
            }
            else if (kw.SequenceEqual("S_REC_LAYOUT"u8))
            {
                if (!ReadWord(ref lexer, "MOD_COMMON", tok.Line, "record layout", out _))
                    return false;
            }
            else
            {
                lexer.SetError($"line {tok.Line}: MOD_COMMON keyword {tok.DecodeText()} not supported");
                return false;
            }
        }

        if (!lexer.HasError)
            lexer.SetError($"/begin MOD_COMMON of line {startLine} never closed (inside MODULE)");
        return false;
    }

    private static bool ParseModPar(
        ref A2lLexer lexer,
        int startLine,
        out uint? epkAddress,
        out string? epk,
        out long ecuCalibrationOffset,
        List<A2lMemorySegment> segments)
    {
        epkAddress = null;
        epk = null;
        ecuCalibrationOffset = 0;

        if (!ReadString(ref lexer, "MOD_PAR", startLine, "comment", out _))
            return false;

        long? calOffset = null;

        while (lexer.TryNext(out A2lToken tok))
        {
            if (tok.IsWord("/end"u8))
            {
                ecuCalibrationOffset = calOffset ?? 0;
                return ExpectEnd(ref lexer, tok.Line, "MOD_PAR"u8, startLine);
            }

            if (tok.IsWord("/begin"u8))
            {
                if (!lexer.TryNext(out A2lToken subTok) || subTok.Kind != A2lTokenKind.Word)
                {
                    lexer.SetError($"line {tok.Line}: /begin without a block name");
                    return false;
                }

                if (subTok.Raw.SequenceEqual("MEMORY_SEGMENT"u8))
                {
                    A2lMemorySegment? seg = ParseMemorySegment(ref lexer, tok.Line);
                    if (seg is null)
                        return false;
                    segments.Add(seg);
                }
                else
                {
                    if (!lexer.SkipBlock(subTok.Raw, tok.Line, currentDepth: 4))
                        return false;
                }

                continue;
            }

            if (tok.Kind != A2lTokenKind.Word)
                continue;

            ReadOnlySpan<byte> kw = tok.Raw;
            if (kw.SequenceEqual("ADDR_EPK"u8))
            {
                if (!ReadUInt32(ref lexer, "MOD_PAR", tok.Line, "ADDR_EPK address", out uint addr))
                    return false;
                if (epkAddress.HasValue && epkAddress.Value != addr)
                {
                    lexer.SetError($"line {tok.Line}: ADDR_EPK given twice, differently");
                    return false;
                }

                epkAddress = addr;
            }
            else if (kw.SequenceEqual("EPK"u8))
            {
                if (!ReadString(ref lexer, "MOD_PAR", tok.Line, "EPK text", out string text))
                    return false;
                if (epk is not null && epk != text)
                {
                    lexer.SetError($"line {tok.Line}: EPK given twice, differently");
                    return false;
                }

                epk = text;
            }
            else if (kw.SequenceEqual("SYSTEM_CONSTANT"u8))
            {
                if (!ReadString(ref lexer, "MOD_PAR", tok.Line, "system constant name", out _)
                    || !ReadString(ref lexer, "MOD_PAR", tok.Line, "system constant value", out _))
                    return false;
            }
            else if (kw.SequenceEqual("VERSION"u8)
                || kw.SequenceEqual("SUPPLIER"u8)
                || kw.SequenceEqual("CUSTOMER"u8)
                || kw.SequenceEqual("CUSTOMER_NO"u8)
                || kw.SequenceEqual("USER"u8)
                || kw.SequenceEqual("PHONE_NO"u8)
                || kw.SequenceEqual("ECU"u8)
                || kw.SequenceEqual("CPU_TYPE"u8))
            {
                if (!ReadString(ref lexer, "MOD_PAR", tok.Line, "metadata value", out _))
                    return false;
            }
            else if (kw.SequenceEqual("NO_OF_INTERFACES"u8))
            {
                if (!ReadInt64(ref lexer, "MOD_PAR", tok.Line, "integer value", out _))
                    return false;
            }
            else if (kw.SequenceEqual("ECU_CALIBRATION_OFFSET"u8))
            {
                if (!ReadInt64(ref lexer, "MOD_PAR", tok.Line, "ECU_CALIBRATION_OFFSET", out long off))
                    return false;
                if (calOffset.HasValue && calOffset.Value != off)
                {
                    lexer.SetError($"line {tok.Line}: ECU_CALIBRATION_OFFSET given twice, differently");
                    return false;
                }

                calOffset = off;
            }
        }

        if (!lexer.HasError)
            lexer.SetError($"/begin MOD_PAR of line {startLine} never closed (inside MODULE)");
        return false;
    }

    private static A2lMemorySegment? ParseMemorySegment(ref A2lLexer lexer, int startLine)
    {
        if (!ReadWord(ref lexer, "MEMORY_SEGMENT", startLine, "segment name", out string name)
            || !ReadString(ref lexer, "MEMORY_SEGMENT", startLine, "segment description", out string longId)
            || !ReadWord(ref lexer, "MEMORY_SEGMENT", startLine, "program type", out string prgType)
            || !ReadWord(ref lexer, "MEMORY_SEGMENT", startLine, "memory type", out string memType)
            || !ReadWord(ref lexer, "MEMORY_SEGMENT", startLine, "attribute", out string attribute)
            || !ReadUInt32(ref lexer, "MEMORY_SEGMENT", startLine, "segment address", out uint address)
            || !ReadUInt32(ref lexer, "MEMORY_SEGMENT", startLine, "segment size", out uint size))
        {
            return null;
        }

        var offsets = new List<long>(5);
        for (int i = 0; i < 5; i++)
        {
            if (!lexer.TryPeek(out A2lToken peek))
            {
                if (!lexer.HasError)
                    lexer.SetError($"/begin MEMORY_SEGMENT of line {startLine} never closed");
                return null;
            }

            if (peek.IsWord("/begin"u8) || peek.IsWord("/end"u8))
                break;

            if (!ReadInt64(ref lexer, "MEMORY_SEGMENT", peek.Line, "segment offset", out long off))
                return null;
            offsets.Add(off);
        }

        while (lexer.TryNext(out A2lToken tok))
        {
            if (tok.IsWord("/end"u8))
            {
                if (!ExpectEnd(ref lexer, tok.Line, "MEMORY_SEGMENT"u8, startLine))
                    return null;

                return new A2lMemorySegment(name, longId, prgType, memType, attribute, address, size, offsets);
            }

            if (tok.IsWord("/begin"u8))
            {
                if (!lexer.TryNext(out A2lToken subTok) || subTok.Kind != A2lTokenKind.Word)
                {
                    lexer.SetError($"line {tok.Line}: /begin without a block name");
                    return null;
                }

                if (!lexer.SkipBlock(subTok.Raw, tok.Line, currentDepth: 5))
                    return null;
            }
        }

        if (!lexer.HasError)
            lexer.SetError($"/begin MEMORY_SEGMENT of line {startLine} never closed");
        return null;
    }

    private static A2lCharacteristic? ParseCharacteristic(ref A2lLexer lexer, int startLine)
    {
        if (!ReadWord(ref lexer, "CHARACTERISTIC", startLine, "name", out string name)
            || !ReadString(ref lexer, "CHARACTERISTIC", startLine, "long description", out string longDesc)
            || !ReadCharKind(ref lexer, startLine, out A2lCharKind kind)
            || !ReadUInt32(ref lexer, "CHARACTERISTIC", startLine, "address", out uint address)
            || !ReadWord(ref lexer, "CHARACTERISTIC", startLine, "record layout", out string deposit)
            || !ReadDouble(ref lexer, "CHARACTERISTIC", startLine, "max diff", out double maxDiff)
            || !ReadWord(ref lexer, "CHARACTERISTIC", startLine, "conversion", out string conversion)
            || !ReadDoubleWithText(ref lexer, "CHARACTERISTIC", startLine, "lower limit", out double lower, out string lowerText)
            || !ReadDoubleWithText(ref lexer, "CHARACTERISTIC", startLine, "upper limit", out double upper, out string upperText))
        {
            return null;
        }

        uint? number = null;
        IReadOnlyList<uint>? matrixDim = null;
        ulong? bitMask = null;
        bool? byteOrderBe = null;
        double? extLower = null;
        double? extUpper = null;
        string? format = null;
        string? displayId = null;
        string? physUnit = null;
        bool readOnly = false;
        bool? calBarred = null;
        var axes = new List<A2lAxisDescr>();

        while (lexer.TryNext(out A2lToken tok))
        {
            if (tok.IsWord("/end"u8))
            {
                if (!ExpectEnd(ref lexer, tok.Line, "CHARACTERISTIC"u8, startLine))
                    return null;

                return new A2lCharacteristic
                {
                    Name = name,
                    LongDescription = longDesc,
                    Kind = kind,
                    Address = address,
                    Deposit = deposit,
                    MaxDiff = maxDiff,
                    Conversion = conversion,
                    LowerLimit = lower,
                    UpperLimit = upper,
                    LowerLimitText = lowerText,
                    UpperLimitText = upperText,
                    Number = number,
                    MatrixDim = matrixDim,
                    BitMask = bitMask,
                    ByteOrderBigEndian = byteOrderBe,
                    ExtendedLower = extLower,
                    ExtendedUpper = extUpper,
                    Format = format,
                    DisplayIdentifier = displayId,
                    PhysUnit = physUnit,
                    ReadOnly = readOnly,
                    Axes = axes,
                    Line = startLine,
                };
            }

            if (tok.IsWord("/begin"u8))
            {
                if (!lexer.TryNext(out A2lToken subTok) || subTok.Kind != A2lTokenKind.Word)
                {
                    lexer.SetError($"line {tok.Line}: /begin without a block name");
                    return null;
                }

                ReadOnlySpan<byte> sub = subTok.Raw;
                if (sub.SequenceEqual("AXIS_DESCR"u8))
                {
                    A2lAxisDescr? ax = ParseAxisDescr(ref lexer, tok.Line);
                    if (ax is null)
                        return null;
                    axes.Add(ax);
                }
                else if (sub.SequenceEqual("IF_DATA"u8)
                    || sub.SequenceEqual("FUNCTION_LIST"u8)
                    || sub.SequenceEqual("ANNOTATION"u8)
                    || sub.SequenceEqual("MAP_LIST"u8)
                    || sub.SequenceEqual("DEPENDENT_CHARACTERISTIC"u8)
                    || sub.SequenceEqual("VIRTUAL_CHARACTERISTIC"u8))
                {
                    if (!lexer.SkipBlock(sub, tok.Line, currentDepth: 4))
                        return null;
                }
                else
                {
                    lexer.SetError($"line {tok.Line}: CHARACTERISTIC {name}: block {subTok.DecodeText()} not supported");
                    return null;
                }

                continue;
            }

            if (tok.Kind != A2lTokenKind.Word)
            {
                lexer.SetError($"line {tok.Line}: CHARACTERISTIC {name}: expected keyword, found a string");
                return null;
            }

            ReadOnlySpan<byte> kw = tok.Raw;
            if (kw.SequenceEqual("FORMAT"u8))
            {
                if (!ReadString(ref lexer, "CHARACTERISTIC", tok.Line, "format", out string f)
                    || !SetOnceRef(ref lexer, ref format, f, "FORMAT", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("NUMBER"u8))
            {
                if (!ReadUInt32(ref lexer, "CHARACTERISTIC", tok.Line, "number", out uint n)
                    || !SetOnce(ref lexer, ref number, n, "NUMBER", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("MATRIX_DIM"u8))
            {
                if (!ReadUInt32(ref lexer, "CHARACTERISTIC", tok.Line, "matrix dimension", out uint d0))
                    return null;
                var dims = new List<uint>(5) { d0 };
                while (dims.Count < 5 && lexer.TryPeek(out A2lToken next)
                    && next.Kind == A2lTokenKind.Word
                    && A2lNumbers.TryParseUInt32(next.Raw, out uint dn))
                {
                    lexer.TryNext(out _);
                    dims.Add(dn);
                }

                if (lexer.HasError)
                    return null;
                if (!SetOnceRef<IReadOnlyList<uint>>(ref lexer, ref matrixDim, dims, "MATRIX_DIM", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("BIT_MASK"u8))
            {
                if (!ReadUInt64(ref lexer, "CHARACTERISTIC", tok.Line, "bit mask", out ulong mask)
                    || !SetOnce(ref lexer, ref bitMask, mask, "BIT_MASK", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("BYTE_ORDER"u8))
            {
                if (!ReadByteOrder(ref lexer, "CHARACTERISTIC", tok.Line, out bool be)
                    || !SetOnce(ref lexer, ref byteOrderBe, be, "BYTE_ORDER", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("EXTENDED_LIMITS"u8))
            {
                if (!ReadDouble(ref lexer, "CHARACTERISTIC", tok.Line, "extended lower", out double el)
                    || !ReadDouble(ref lexer, "CHARACTERISTIC", tok.Line, "extended upper", out double eu))
                    return null;
                if (!SetOnce(ref lexer, ref extLower, el, "EXTENDED_LIMITS", tok.Line))
                    return null;
                extUpper = eu;
            }
            else if (kw.SequenceEqual("DISPLAY_IDENTIFIER"u8))
            {
                if (!ReadWordOrString(ref lexer, "CHARACTERISTIC", tok.Line, "display identifier", out string id)
                    || !SetOnceRef(ref lexer, ref displayId, id, "DISPLAY_IDENTIFIER", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("PHYS_UNIT"u8))
            {
                if (!ReadString(ref lexer, "CHARACTERISTIC", tok.Line, "physical unit", out string u)
                    || !SetOnceRef(ref lexer, ref physUnit, u, "PHYS_UNIT", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("READ_ONLY"u8))
            {
                readOnly = true;
            }
            else if (kw.SequenceEqual("CALIBRATION_ACCESS"u8))
            {
                if (!ReadCalibrationBarred(ref lexer, tok.Line, out bool barred)
                    || !SetOnce(ref lexer, ref calBarred, barred, "CALIBRATION_ACCESS", tok.Line))
                    return null;
                if (barred)
                    readOnly = true;
            }
            else if (kw.SequenceEqual("COMPARISON_QUANTITY"u8)
                || kw.SequenceEqual("REF_MEMORY_SEGMENT"u8)
                || kw.SequenceEqual("ENCODING"u8)
                || kw.SequenceEqual("DEPOSIT"u8))
            {
                if (!ReadWord(ref lexer, "CHARACTERISTIC", tok.Line, "keyword argument", out _))
                    return null;
            }
            else if (kw.SequenceEqual("MODEL_LINK"u8))
            {
                if (!ReadString(ref lexer, "CHARACTERISTIC", tok.Line, "model link", out _))
                    return null;
            }
            else if (kw.SequenceEqual("STEP_SIZE"u8))
            {
                if (!ReadDouble(ref lexer, "CHARACTERISTIC", tok.Line, "step size", out _))
                    return null;
            }
            else if (kw.SequenceEqual("MAX_REFRESH"u8))
            {
                if (!ReadUInt32(ref lexer, "CHARACTERISTIC", tok.Line, "scaling unit", out _)
                    || !ReadUInt32(ref lexer, "CHARACTERISTIC", tok.Line, "rate", out _))
                    return null;
            }
            else if (kw.SequenceEqual("SYMBOL_LINK"u8))
            {
                if (!ReadString(ref lexer, "CHARACTERISTIC", tok.Line, "symbol", out _)
                    || !ReadInt64(ref lexer, "CHARACTERISTIC", tok.Line, "offset", out _))
                    return null;
            }
            else if (kw.SequenceEqual("ECU_ADDRESS_EXTENSION"u8))
            {
                if (!ReadInt64(ref lexer, "CHARACTERISTIC", tok.Line, "address extension", out long ext))
                    return null;
                if (ext != 0)
                {
                    lexer.SetError($"line {tok.Line}: ECU_ADDRESS_EXTENSION other than 0 is not supported");
                    return null;
                }
            }
            else if (kw.SequenceEqual("GUARD_RAILS"u8)
                || kw.SequenceEqual("DISCRETE"u8)
                || kw.SequenceEqual("MUTEX"u8))
            {
                // Flag keywords without arguments.
            }
            else
            {
                lexer.SetError($"line {tok.Line}: CHARACTERISTIC {name}: keyword {tok.DecodeText()} not supported");
                return null;
            }
        }

        if (!lexer.HasError)
            lexer.SetError($"/begin CHARACTERISTIC of line {startLine} never closed");
        return null;
    }

    private static A2lAxisDescr? ParseAxisDescr(ref A2lLexer lexer, int startLine)
    {
        if (!ReadAxisAttr(ref lexer, startLine, out A2lAxisAttr attr)
            || !ReadWord(ref lexer, "AXIS_DESCR", startLine, "input quantity", out string input)
            || !ReadWord(ref lexer, "AXIS_DESCR", startLine, "conversion", out string conversion)
            || !ReadUInt32(ref lexer, "AXIS_DESCR", startLine, "max axis points", out uint maxPoints)
            || !ReadDouble(ref lexer, "AXIS_DESCR", startLine, "lower limit", out double lower)
            || !ReadDouble(ref lexer, "AXIS_DESCR", startLine, "upper limit", out double upper))
        {
            return null;
        }

        string? axisPtsRef = null;
        string? curveAxisRef = null;
        A2lFixAxis? fixAxis = null;
        bool? byteOrderBe = null;
        string? deposit = null;
        string? format = null;
        double? maxGrad = null;
        double? extLower = null;
        double? extUpper = null;
        string? physUnit = null;
        bool readOnly = false;

        while (lexer.TryNext(out A2lToken tok))
        {
            if (tok.IsWord("/end"u8))
            {
                if (!ExpectEnd(ref lexer, tok.Line, "AXIS_DESCR"u8, startLine))
                    return null;

                return new A2lAxisDescr
                {
                    Attr = attr,
                    InputQuantity = input,
                    Conversion = conversion,
                    MaxAxisPoints = maxPoints,
                    LowerLimit = lower,
                    UpperLimit = upper,
                    AxisPtsRef = axisPtsRef,
                    CurveAxisRef = curveAxisRef,
                    FixAxis = fixAxis,
                    ByteOrderBigEndian = byteOrderBe,
                    Deposit = deposit,
                    Format = format,
                    MaxGrad = maxGrad,
                    ExtendedLower = extLower,
                    ExtendedUpper = extUpper,
                    PhysUnit = physUnit,
                    ReadOnly = readOnly,
                    Line = startLine,
                };
            }

            if (tok.IsWord("/begin"u8))
            {
                if (!lexer.TryNext(out A2lToken subTok) || subTok.Kind != A2lTokenKind.Word)
                {
                    lexer.SetError($"line {tok.Line}: /begin without a block name");
                    return null;
                }

                if (subTok.Raw.SequenceEqual("FIX_AXIS_PAR_LIST"u8))
                {
                    A2lFixAxisParList? list = ParseFixAxisParList(ref lexer, tok.Line);
                    if (list is null)
                        return null;
                    if (!SetOnceRef(ref lexer, ref fixAxis, (A2lFixAxis)list, "FIX_AXIS_PAR*", tok.Line))
                        return null;
                }
                else if (subTok.Raw.SequenceEqual("ANNOTATION"u8))
                {
                    if (!lexer.SkipBlock(subTok.Raw, tok.Line, currentDepth: 5))
                        return null;
                }
                else
                {
                    lexer.SetError($"line {tok.Line}: AXIS_DESCR block {subTok.DecodeText()} not supported");
                    return null;
                }

                continue;
            }

            if (tok.Kind != A2lTokenKind.Word)
            {
                lexer.SetError($"line {tok.Line}: expected AXIS_DESCR keyword, found a string");
                return null;
            }

            ReadOnlySpan<byte> kw = tok.Raw;
            if (kw.SequenceEqual("AXIS_PTS_REF"u8))
            {
                if (!ReadWord(ref lexer, "AXIS_DESCR", tok.Line, "axis reference", out string r)
                    || !SetOnceRef(ref lexer, ref axisPtsRef, r, "AXIS_PTS_REF", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("CURVE_AXIS_REF"u8))
            {
                if (!ReadWord(ref lexer, "AXIS_DESCR", tok.Line, "curve axis reference", out string r)
                    || !SetOnceRef(ref lexer, ref curveAxisRef, r, "CURVE_AXIS_REF", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("FIX_AXIS_PAR"u8))
            {
                if (!ReadDouble(ref lexer, "AXIS_DESCR", tok.Line, "offset", out double off)
                    || !ReadInt32(ref lexer, "AXIS_DESCR", tok.Line, "shift", out int shift)
                    || !ReadUInt32(ref lexer, "AXIS_DESCR", tok.Line, "point count", out uint count))
                    return null;
                if (!SetOnceRef<A2lFixAxis>(ref lexer, ref fixAxis, new A2lFixAxisPar(off, shift, count), "FIX_AXIS_PAR*", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("FIX_AXIS_PAR_DIST"u8))
            {
                if (!ReadDouble(ref lexer, "AXIS_DESCR", tok.Line, "offset", out double off)
                    || !ReadDouble(ref lexer, "AXIS_DESCR", tok.Line, "distance", out double dist)
                    || !ReadUInt32(ref lexer, "AXIS_DESCR", tok.Line, "point count", out uint count))
                    return null;
                if (!SetOnceRef<A2lFixAxis>(ref lexer, ref fixAxis, new A2lFixAxisParDist(off, dist, count), "FIX_AXIS_PAR*", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("BYTE_ORDER"u8))
            {
                if (!ReadByteOrder(ref lexer, "AXIS_DESCR", tok.Line, out bool be)
                    || !SetOnce(ref lexer, ref byteOrderBe, be, "BYTE_ORDER", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("DEPOSIT"u8))
            {
                if (!ReadWord(ref lexer, "AXIS_DESCR", tok.Line, "deposit", out string dep)
                    || !SetOnceRef(ref lexer, ref deposit, dep, "DEPOSIT", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("FORMAT"u8))
            {
                if (!ReadString(ref lexer, "AXIS_DESCR", tok.Line, "format", out string f)
                    || !SetOnceRef(ref lexer, ref format, f, "FORMAT", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("MAX_GRAD"u8))
            {
                if (!ReadDouble(ref lexer, "AXIS_DESCR", tok.Line, "max grad", out double mg)
                    || !SetOnce(ref lexer, ref maxGrad, mg, "MAX_GRAD", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("EXTENDED_LIMITS"u8))
            {
                if (!ReadDouble(ref lexer, "AXIS_DESCR", tok.Line, "extended lower", out double el)
                    || !ReadDouble(ref lexer, "AXIS_DESCR", tok.Line, "extended upper", out double eu))
                    return null;
                if (!SetOnce(ref lexer, ref extLower, el, "EXTENDED_LIMITS", tok.Line))
                    return null;
                extUpper = eu;
            }
            else if (kw.SequenceEqual("STEP_SIZE"u8))
            {
                if (!ReadDouble(ref lexer, "AXIS_DESCR", tok.Line, "step size", out _))
                    return null;
            }
            else if (kw.SequenceEqual("MONOTONY"u8))
            {
                if (!ReadWord(ref lexer, "AXIS_DESCR", tok.Line, "monotony", out _))
                    return null;
            }
            else if (kw.SequenceEqual("PHYS_UNIT"u8))
            {
                if (!ReadString(ref lexer, "AXIS_DESCR", tok.Line, "physical unit", out string u)
                    || !SetOnceRef(ref lexer, ref physUnit, u, "PHYS_UNIT", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("READ_ONLY"u8))
            {
                readOnly = true;
            }
            else
            {
                lexer.SetError($"line {tok.Line}: AXIS_DESCR keyword {tok.DecodeText()} not supported");
                return null;
            }
        }

        if (!lexer.HasError)
            lexer.SetError($"/begin AXIS_DESCR of line {startLine} never closed");
        return null;
    }

    private static A2lFixAxisParList? ParseFixAxisParList(ref A2lLexer lexer, int startLine)
    {
        var values = new List<double>();
        while (lexer.TryNext(out A2lToken tok))
        {
            if (tok.IsWord("/end"u8))
            {
                if (!ExpectEnd(ref lexer, tok.Line, "FIX_AXIS_PAR_LIST"u8, startLine))
                    return null;
                return new A2lFixAxisParList(values);
            }

            if (tok.Kind != A2lTokenKind.Word || !A2lNumbers.TryParseDouble(tok.Raw, out double v))
            {
                lexer.SetError($"line {tok.Line}: FIX_AXIS_PAR_LIST: invalid numeric value {tok.DecodeText()}");
                return null;
            }

            values.Add(v);
        }

        if (!lexer.HasError)
            lexer.SetError($"/begin FIX_AXIS_PAR_LIST of line {startLine} never closed");
        return null;
    }

    private static A2lAxisPts? ParseAxisPts(ref A2lLexer lexer, int startLine)
    {
        if (!ReadWord(ref lexer, "AXIS_PTS", startLine, "name", out string name)
            || !ReadString(ref lexer, "AXIS_PTS", startLine, "long description", out string longDesc)
            || !ReadUInt32(ref lexer, "AXIS_PTS", startLine, "address", out uint address)
            || !ReadWord(ref lexer, "AXIS_PTS", startLine, "input quantity", out string input)
            || !ReadWord(ref lexer, "AXIS_PTS", startLine, "record layout", out string deposit)
            || !ReadDouble(ref lexer, "AXIS_PTS", startLine, "max diff", out double maxDiff)
            || !ReadWord(ref lexer, "AXIS_PTS", startLine, "conversion", out string conversion)
            || !ReadUInt32(ref lexer, "AXIS_PTS", startLine, "max axis points", out uint maxPoints)
            || !ReadDouble(ref lexer, "AXIS_PTS", startLine, "lower limit", out double lower)
            || !ReadDouble(ref lexer, "AXIS_PTS", startLine, "upper limit", out double upper))
        {
            return null;
        }

        bool? byteOrderBe = null;
        string? depositMode = null;
        string? format = null;
        string? physUnit = null;
        bool readOnly = false;

        while (lexer.TryNext(out A2lToken tok))
        {
            if (tok.IsWord("/end"u8))
            {
                if (!ExpectEnd(ref lexer, tok.Line, "AXIS_PTS"u8, startLine))
                    return null;

                return new A2lAxisPts
                {
                    Name = name,
                    LongDescription = longDesc,
                    Address = address,
                    InputQuantity = input,
                    Deposit = deposit,
                    MaxDiff = maxDiff,
                    Conversion = conversion,
                    MaxAxisPoints = maxPoints,
                    LowerLimit = lower,
                    UpperLimit = upper,
                    ByteOrderBigEndian = byteOrderBe,
                    DepositMode = depositMode,
                    Format = format,
                    PhysUnit = physUnit,
                    ReadOnly = readOnly,
                    Line = startLine,
                };
            }

            if (tok.IsWord("/begin"u8))
            {
                if (!lexer.TryNext(out A2lToken subTok) || subTok.Kind != A2lTokenKind.Word)
                {
                    lexer.SetError($"line {tok.Line}: /begin without a block name");
                    return null;
                }

                if (subTok.Raw.SequenceEqual("IF_DATA"u8)
                    || subTok.Raw.SequenceEqual("FUNCTION_LIST"u8)
                    || subTok.Raw.SequenceEqual("ANNOTATION"u8))
                {
                    if (!lexer.SkipBlock(subTok.Raw, tok.Line, currentDepth: 4))
                        return null;
                }
                else
                {
                    lexer.SetError($"line {tok.Line}: AXIS_PTS {name}: block {subTok.DecodeText()} not supported");
                    return null;
                }

                continue;
            }

            if (tok.Kind != A2lTokenKind.Word)
            {
                lexer.SetError($"line {tok.Line}: AXIS_PTS {name}: expected keyword, found a string");
                return null;
            }

            ReadOnlySpan<byte> kw = tok.Raw;
            if (kw.SequenceEqual("FORMAT"u8))
            {
                if (!ReadString(ref lexer, "AXIS_PTS", tok.Line, "format", out string f)
                    || !SetOnceRef(ref lexer, ref format, f, "FORMAT", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("BYTE_ORDER"u8))
            {
                if (!ReadByteOrder(ref lexer, "AXIS_PTS", tok.Line, out bool be)
                    || !SetOnce(ref lexer, ref byteOrderBe, be, "BYTE_ORDER", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("DEPOSIT"u8))
            {
                if (!ReadWord(ref lexer, "AXIS_PTS", tok.Line, "deposit", out string dep)
                    || !SetOnceRef(ref lexer, ref depositMode, dep, "DEPOSIT", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("CALIBRATION_ACCESS"u8))
            {
                if (!ReadCalibrationBarred(ref lexer, tok.Line, out bool barred))
                    return null;
                if (barred)
                    readOnly = true;
            }
            else if (kw.SequenceEqual("DISPLAY_IDENTIFIER"u8))
            {
                if (!ReadWordOrString(ref lexer, "AXIS_PTS", tok.Line, "display identifier", out _))
                    return null;
            }
            else if (kw.SequenceEqual("REF_MEMORY_SEGMENT"u8) || kw.SequenceEqual("MONOTONY"u8))
            {
                if (!ReadWord(ref lexer, "AXIS_PTS", tok.Line, "keyword argument", out _))
                    return null;
            }
            else if (kw.SequenceEqual("PHYS_UNIT"u8))
            {
                if (!ReadString(ref lexer, "AXIS_PTS", tok.Line, "physical unit", out string u)
                    || !SetOnceRef(ref lexer, ref physUnit, u, "PHYS_UNIT", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("MODEL_LINK"u8))
            {
                if (!ReadString(ref lexer, "AXIS_PTS", tok.Line, "model link", out _))
                    return null;
            }
            else if (kw.SequenceEqual("EXTENDED_LIMITS"u8))
            {
                if (!ReadDouble(ref lexer, "AXIS_PTS", tok.Line, "extended lower", out _)
                    || !ReadDouble(ref lexer, "AXIS_PTS", tok.Line, "extended upper", out _))
                    return null;
            }
            else if (kw.SequenceEqual("STEP_SIZE"u8))
            {
                if (!ReadDouble(ref lexer, "AXIS_PTS", tok.Line, "step size", out _))
                    return null;
            }
            else if (kw.SequenceEqual("MAX_REFRESH"u8))
            {
                if (!ReadUInt32(ref lexer, "AXIS_PTS", tok.Line, "scaling unit", out _)
                    || !ReadUInt32(ref lexer, "AXIS_PTS", tok.Line, "rate", out _))
                    return null;
            }
            else if (kw.SequenceEqual("SYMBOL_LINK"u8))
            {
                if (!ReadString(ref lexer, "AXIS_PTS", tok.Line, "symbol", out _)
                    || !ReadInt64(ref lexer, "AXIS_PTS", tok.Line, "offset", out _))
                    return null;
            }
            else if (kw.SequenceEqual("ECU_ADDRESS_EXTENSION"u8))
            {
                if (!ReadInt64(ref lexer, "AXIS_PTS", tok.Line, "address extension", out long ext))
                    return null;
                if (ext != 0)
                {
                    lexer.SetError($"line {tok.Line}: ECU_ADDRESS_EXTENSION other than 0 is not supported");
                    return null;
                }
            }
            else if (kw.SequenceEqual("READ_ONLY"u8))
            {
                readOnly = true;
            }
            else if (kw.SequenceEqual("GUARD_RAILS"u8))
            {
                // Flag keyword.
            }
            else
            {
                lexer.SetError($"line {tok.Line}: AXIS_PTS {name}: keyword {tok.DecodeText()} not supported");
                return null;
            }
        }

        if (!lexer.HasError)
            lexer.SetError($"/begin AXIS_PTS of line {startLine} never closed");
        return null;
    }

    private static A2lCompuMethod? ParseCompuMethod(ref A2lLexer lexer, int startLine)
    {
        if (!ReadWord(ref lexer, "COMPU_METHOD", startLine, "name", out string name)
            || !ReadString(ref lexer, "COMPU_METHOD", startLine, "long description", out string longDesc)
            || !ReadCompuKind(ref lexer, name, startLine, out A2lCompuKind kind)
            || !ReadString(ref lexer, "COMPU_METHOD", startLine, "format", out string format)
            || !ReadString(ref lexer, "COMPU_METHOD", startLine, "unit", out string unit))
        {
            return null;
        }

        double[]? coeffs = null;
        (double A, double B)? coeffsLinear = null;
        string? compuTabRef = null;
        string? formula = null;
        string? formulaInv = null;

        while (lexer.TryNext(out A2lToken tok))
        {
            if (tok.IsWord("/end"u8))
            {
                if (!ExpectEnd(ref lexer, tok.Line, "COMPU_METHOD"u8, startLine))
                    return null;

                bool valid = kind switch
                {
                    A2lCompuKind.Identical => coeffs is null && !coeffsLinear.HasValue && compuTabRef is null && formula is null,
                    A2lCompuKind.RatFunc => coeffs is not null && !coeffsLinear.HasValue && compuTabRef is null && formula is null,
                    A2lCompuKind.Linear => coeffs is null && coeffsLinear.HasValue && compuTabRef is null && formula is null,
                    A2lCompuKind.Form => coeffs is null && !coeffsLinear.HasValue && compuTabRef is null && formula is not null,
                    A2lCompuKind.TabIntp or A2lCompuKind.TabNoIntp or A2lCompuKind.TabVerb =>
                        coeffs is null && !coeffsLinear.HasValue && compuTabRef is not null && formula is null,
                    _ => false,
                };

                if (!valid)
                {
                    lexer.SetError($"line {startLine}: COMPU_METHOD {name}: its keywords do not fit its type {kind}");
                    return null;
                }

                return new A2lCompuMethod
                {
                    Name = name,
                    LongDescription = longDesc,
                    Kind = kind,
                    Format = format,
                    Unit = unit,
                    Coeffs = coeffs,
                    CoeffsLinear = coeffsLinear,
                    CompuTabRef = compuTabRef,
                    Formula = formula,
                    FormulaInv = formulaInv,
                    Line = startLine,
                };
            }

            if (tok.IsWord("/begin"u8))
            {
                if (!lexer.TryNext(out A2lToken subTok) || subTok.Kind != A2lTokenKind.Word)
                {
                    lexer.SetError($"line {tok.Line}: /begin without a block name");
                    return null;
                }

                if (subTok.Raw.SequenceEqual("FORMULA"u8))
                {
                    if (!ParseFormulaBlock(ref lexer, tok.Line, out string fx, out string? gx))
                        return null;
                    if (!SetOnceRef(ref lexer, ref formula, fx, "FORMULA", tok.Line))
                        return null;
                    formulaInv = gx;
                }
                else
                {
                    lexer.SetError($"line {tok.Line}: COMPU_METHOD {name}: block {subTok.DecodeText()} not supported");
                    return null;
                }

                continue;
            }

            if (tok.Kind != A2lTokenKind.Word)
            {
                lexer.SetError($"line {tok.Line}: COMPU_METHOD {name}: expected keyword, found a string");
                return null;
            }

            ReadOnlySpan<byte> kw = tok.Raw;
            if (kw.SequenceEqual("COEFFS"u8))
            {
                var c = new double[6];
                for (int i = 0; i < 6; i++)
                {
                    if (!ReadDouble(ref lexer, "COMPU_METHOD", tok.Line, "coefficient", out c[i]))
                        return null;
                }

                if (!SetOnceRef(ref lexer, ref coeffs, c, "COEFFS", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("COEFFS_LINEAR"u8))
            {
                if (!ReadDouble(ref lexer, "COMPU_METHOD", tok.Line, "a", out double a)
                    || !ReadDouble(ref lexer, "COMPU_METHOD", tok.Line, "b", out double b))
                    return null;
                if (!SetOnce(ref lexer, ref coeffsLinear, (a, b), "COEFFS_LINEAR", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("COMPU_TAB_REF"u8))
            {
                if (!ReadWord(ref lexer, "COMPU_METHOD", tok.Line, "table reference", out string tab)
                    || !SetOnceRef(ref lexer, ref compuTabRef, tab, "COMPU_TAB_REF", tok.Line))
                    return null;
            }
            else if (kw.SequenceEqual("REF_UNIT"u8) || kw.SequenceEqual("STATUS_STRING_REF"u8))
            {
                if (!ReadWord(ref lexer, "COMPU_METHOD", tok.Line, "reference", out _))
                    return null;
            }
            else
            {
                lexer.SetError($"line {tok.Line}: COMPU_METHOD {name}: keyword {tok.DecodeText()} not supported");
                return null;
            }
        }

        if (!lexer.HasError)
            lexer.SetError($"/begin COMPU_METHOD of line {startLine} never closed");
        return null;
    }

    private static bool ParseFormulaBlock(ref A2lLexer lexer, int startLine, out string fx, out string? gx)
    {
        fx = string.Empty;
        gx = null;

        if (!ReadString(ref lexer, "FORMULA", startLine, "formula expression", out fx))
            return false;

        while (lexer.TryNext(out A2lToken tok))
        {
            if (tok.IsWord("/end"u8))
                return ExpectEnd(ref lexer, tok.Line, "FORMULA"u8, startLine);

            if (tok.IsWord("FORMULA_INV"u8))
            {
                if (!ReadString(ref lexer, "FORMULA", tok.Line, "inverse formula", out string inv)
                    || !SetOnceRef(ref lexer, ref gx, inv, "FORMULA_INV", tok.Line))
                    return false;
            }
            else
            {
                lexer.SetError($"line {tok.Line}: FORMULA: unexpected token {tok.DecodeText()}");
                return false;
            }
        }

        if (!lexer.HasError)
            lexer.SetError($"/begin FORMULA of line {startLine} never closed");
        return false;
    }

    private static A2lCompuTab? ParseCompuTab(ref A2lLexer lexer, int startLine)
    {
        if (!ReadWord(ref lexer, "COMPU_TAB", startLine, "name", out string name)
            || !ReadString(ref lexer, "COMPU_TAB", startLine, "long description", out _)
            || !ReadWord(ref lexer, "COMPU_TAB", startLine, "conversion type", out string typeStr)
            || !ReadUInt32(ref lexer, "COMPU_TAB", startLine, "number of pairs", out uint count))
        {
            return null;
        }

        bool interpolate;
        if (typeStr == "TAB_INTP")
            interpolate = true;
        else if (typeStr == "TAB_NOINTP")
            interpolate = false;
        else
        {
            lexer.SetError($"line {startLine}: COMPU_TAB {name} type {typeStr} not supported");
            return null;
        }

        if (count > MaxTableEntries)
        {
            lexer.SetError($"line {startLine}: COMPU_TAB {name} pair count {count} exceeds limit");
            return null;
        }

        var pairs = new List<(double Raw, double Phys)>((int)Math.Min(count, 4096));
        for (uint i = 0; i < count; i++)
        {
            if (!ReadDouble(ref lexer, "COMPU_TAB", startLine, "internal value", out double raw)
                || !ReadDouble(ref lexer, "COMPU_TAB", startLine, "physical value", out double phys))
                return null;
            pairs.Add((raw, phys));
        }

        if (!ReadTableTrailer(ref lexer, "COMPU_TAB"u8, name, startLine, out string? defStr, out double? defNum))
            return null;

        return new A2lCompuTab(name, interpolate, pairs, defStr, defNum);
    }

    private static A2lCompuVTab? ParseCompuVTab(ref A2lLexer lexer, int startLine)
    {
        if (!ReadWord(ref lexer, "COMPU_VTAB", startLine, "name", out string name)
            || !ReadString(ref lexer, "COMPU_VTAB", startLine, "long description", out _)
            || !ReadWord(ref lexer, "COMPU_VTAB", startLine, "conversion type", out string typeStr)
            || !ReadUInt32(ref lexer, "COMPU_VTAB", startLine, "number of pairs", out uint count))
        {
            return null;
        }

        if (typeStr != "TAB_VERB")
        {
            lexer.SetError($"line {startLine}: COMPU_VTAB {name} is not TAB_VERB");
            return null;
        }

        if (count > MaxTableEntries)
        {
            lexer.SetError($"line {startLine}: COMPU_VTAB {name} pair count {count} exceeds limit");
            return null;
        }

        var pairs = new List<(double Value, string Text)>((int)Math.Min(count, 4096));
        for (uint i = 0; i < count; i++)
        {
            if (!ReadDouble(ref lexer, "COMPU_VTAB", startLine, "value", out double val)
                || !ReadString(ref lexer, "COMPU_VTAB", startLine, "text", out string text))
                return null;
            pairs.Add((val, text));
        }

        if (!ReadTableTrailer(ref lexer, "COMPU_VTAB"u8, name, startLine, out string? defStr, out _))
            return null;

        return new A2lCompuVTab(name, pairs, defStr);
    }

    private static A2lCompuVTabRange? ParseCompuVTabRange(ref A2lLexer lexer, int startLine)
    {
        if (!ReadWord(ref lexer, "COMPU_VTAB_RANGE", startLine, "name", out string name)
            || !ReadString(ref lexer, "COMPU_VTAB_RANGE", startLine, "long description", out _)
            || !ReadUInt32(ref lexer, "COMPU_VTAB_RANGE", startLine, "number of triples", out uint count))
        {
            return null;
        }

        if (count > MaxTableEntries)
        {
            lexer.SetError($"line {startLine}: COMPU_VTAB_RANGE {name} triple count {count} exceeds limit");
            return null;
        }

        var triples = new List<(double Min, double Max, string Text)>((int)Math.Min(count, 4096));
        for (uint i = 0; i < count; i++)
        {
            if (!ReadDouble(ref lexer, "COMPU_VTAB_RANGE", startLine, "range min", out double lo)
                || !ReadDouble(ref lexer, "COMPU_VTAB_RANGE", startLine, "range max", out double hi)
                || !ReadString(ref lexer, "COMPU_VTAB_RANGE", startLine, "text", out string text))
                return null;
            triples.Add((lo, hi, text));
        }

        if (!ReadTableTrailer(ref lexer, "COMPU_VTAB_RANGE"u8, name, startLine, out string? defStr, out _))
            return null;

        return new A2lCompuVTabRange(name, triples, defStr);
    }

    private static bool ReadTableTrailer(
        ref A2lLexer lexer,
        ReadOnlySpan<byte> blockKind,
        string tableName,
        int startLine,
        out string? defaultValue,
        out double? defaultNumeric)
    {
        defaultValue = null;
        defaultNumeric = null;

        while (lexer.TryNext(out A2lToken tok))
        {
            if (tok.IsWord("/end"u8))
                return ExpectEnd(ref lexer, tok.Line, blockKind, startLine);

            if (tok.IsWord("/begin"u8))
            {
                if (!lexer.TryNext(out A2lToken subTok) || subTok.Kind != A2lTokenKind.Word)
                {
                    lexer.SetError($"line {tok.Line}: /begin without a block name");
                    return false;
                }

                lexer.SetError($"line {tok.Line}: table {tableName}: block {subTok.DecodeText()} not supported");
                return false;
            }

            if (tok.IsWord("DEFAULT_VALUE"u8))
            {
                if (!ReadString(ref lexer, tableName, tok.Line, "default value", out defaultValue))
                    return false;
            }
            else if (tok.IsWord("DEFAULT_VALUE_NUMERIC"u8))
            {
                if (!ReadDouble(ref lexer, tableName, tok.Line, "default numeric value", out double dn))
                    return false;
                defaultNumeric = dn;
            }
            else
            {
                lexer.SetError($"line {tok.Line}: table {tableName}: keyword {tok.DecodeText()} not supported");
                return false;
            }
        }

        if (!lexer.HasError)
            lexer.SetError($"/begin {Encoding.ASCII.GetString(blockKind)} of line {startLine} never closed");
        return false;
    }

    private static A2lRecordLayout? ParseRecordLayout(ref A2lLexer lexer, int startLine)
    {
        if (!ReadWord(ref lexer, "RECORD_LAYOUT", startLine, "name", out string name))
            return null;

        var items = new List<A2lLayoutItem>();
        var fixNoAxisPts = new Dictionary<A2lLayoutAxis, uint>();
        bool staticLayout = false;
        bool staticOffsets = false;
        uint? alignByte = null;
        uint? alignWord = null;
        uint? alignLong = null;
        uint? alignFloat32 = null;
        uint? alignFloat64 = null;
        uint? alignInt64 = null;
        uint? alignFloat16 = null;

        while (lexer.TryNext(out A2lToken tok))
        {
            if (tok.IsWord("/end"u8))
            {
                if (!ExpectEnd(ref lexer, tok.Line, "RECORD_LAYOUT"u8, startLine))
                    return null;

                items.Sort(static (a, b) => a.Position.CompareTo(b.Position));
                for (int i = 1; i < items.Count; i++)
                {
                    if (items[i].Position == items[i - 1].Position)
                    {
                        lexer.SetError($"line {startLine}: RECORD_LAYOUT {name}: position {items[i].Position} used twice");
                        return null;
                    }
                }

                if (alignByte == 0 || alignWord == 0 || alignLong == 0
                    || alignFloat32 == 0 || alignFloat64 == 0 || alignInt64 == 0 || alignFloat16 == 0)
                {
                    lexer.SetError($"line {startLine}: RECORD_LAYOUT {name}: alignment cannot be 0");
                    return null;
                }

                A2lAlignmentOverride? alignOverride = null;
                if (alignByte.HasValue || alignWord.HasValue || alignLong.HasValue
                    || alignFloat32.HasValue || alignFloat64.HasValue || alignInt64.HasValue || alignFloat16.HasValue)
                {
                    alignOverride = new A2lAlignmentOverride(
                        Byte: alignByte,
                        Word: alignWord,
                        Long: alignLong,
                        Float32: alignFloat32,
                        Float64: alignFloat64,
                        Int64: alignInt64,
                        Float16: alignFloat16);
                }

                return new A2lRecordLayout
                {
                    Name = name,
                    Items = items,
                    FixNoAxisPts = fixNoAxisPts,
                    StaticRecordLayout = staticLayout,
                    StaticAddressOffsets = staticOffsets,
                    AlignmentOverride = alignOverride,
                    Line = startLine,
                };
            }

            if (tok.IsWord("/begin"u8))
            {
                if (!lexer.TryNext(out A2lToken subTok) || subTok.Kind != A2lTokenKind.Word)
                {
                    lexer.SetError($"line {tok.Line}: /begin without a block name");
                    return null;
                }

                lexer.SetError($"line {tok.Line}: RECORD_LAYOUT {name}: block {subTok.DecodeText()} not supported");
                return null;
            }

            if (tok.Kind != A2lTokenKind.Word)
            {
                lexer.SetError($"line {tok.Line}: RECORD_LAYOUT {name}: expected keyword, found a string");
                return null;
            }

            ReadOnlySpan<byte> kw = tok.Raw;
            A2lLayoutItem? parsedItem = null;

            if (kw.SequenceEqual("FNC_VALUES"u8))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "position", out uint pos)
                    || !ReadDataType(ref lexer, tok.Line, out A2lDataType dtype)
                    || !ReadFncIndexMode(ref lexer, tok.Line, out A2lIndexMode mode)
                    || !ReadWord(ref lexer, "RECORD_LAYOUT", tok.Line, "addressing", out string addr))
                    return null;
                parsedItem = new A2lLayoutItem(pos, A2lLayoutItemKind.FncValues, A2lLayoutAxis.None, dtype, mode, addr);
            }
            else if (TryMatchAxisPrefix(kw, "AXIS_PTS_"u8, allowW: false, out A2lLayoutAxis apAxis))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "position", out uint pos)
                    || !ReadDataType(ref lexer, tok.Line, out A2lDataType dtype)
                    || !ReadAxisIndexOrder(ref lexer, tok.Line, out A2lIndexMode order)
                    || !ReadWord(ref lexer, "RECORD_LAYOUT", tok.Line, "addressing", out string addr))
                    return null;
                parsedItem = new A2lLayoutItem(pos, A2lLayoutItemKind.AxisPts, apAxis, dtype, order, addr);
            }
            else if (TryMatchAxisPrefix(kw, "NO_AXIS_PTS_"u8, allowW: false, out A2lLayoutAxis noAxis))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "position", out uint pos)
                    || !ReadDataType(ref lexer, tok.Line, out A2lDataType dtype))
                    return null;
                parsedItem = new A2lLayoutItem(pos, A2lLayoutItemKind.NoAxisPts, noAxis, dtype, A2lIndexMode.None, "DIRECT");
            }
            else if (TryMatchAxisPrefix(kw, "FIX_NO_AXIS_PTS_"u8, allowW: false, out A2lLayoutAxis fixAxis))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "fixed axis point count", out uint cnt))
                    return null;
                if (!fixNoAxisPts.TryAdd(fixAxis, cnt))
                {
                    lexer.SetError($"line {tok.Line}: RECORD_LAYOUT {name}: {tok.DecodeText()} used twice");
                    return null;
                }

                continue;
            }
            else if (TryMatchAxisPrefix(kw, "SRC_ADDR_"u8, allowW: false, out A2lLayoutAxis srcAxis))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "position", out uint pos)
                    || !ReadDataType(ref lexer, tok.Line, out A2lDataType dtype))
                    return null;
                parsedItem = new A2lLayoutItem(pos, A2lLayoutItemKind.SrcAddr, srcAxis, dtype, A2lIndexMode.None, "DIRECT");
            }
            else if (TryMatchAxisPrefix(kw, "OFFSET_"u8, allowW: false, out A2lLayoutAxis offAxis))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "position", out uint pos)
                    || !ReadDataType(ref lexer, tok.Line, out A2lDataType dtype))
                    return null;
                parsedItem = new A2lLayoutItem(pos, A2lLayoutItemKind.Offset, offAxis, dtype, A2lIndexMode.None, "DIRECT");
            }
            else if (TryMatchAxisPrefix(kw, "SHIFT_OP_"u8, allowW: false, out A2lLayoutAxis shiftAxis))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "position", out uint pos)
                    || !ReadDataType(ref lexer, tok.Line, out A2lDataType dtype))
                    return null;
                parsedItem = new A2lLayoutItem(pos, A2lLayoutItemKind.ShiftOp, shiftAxis, dtype, A2lIndexMode.None, "DIRECT");
            }
            else if (TryMatchAxisPrefix(kw, "DIST_OP_"u8, allowW: false, out A2lLayoutAxis distAxis))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "position", out uint pos)
                    || !ReadDataType(ref lexer, tok.Line, out A2lDataType dtype))
                    return null;
                parsedItem = new A2lLayoutItem(pos, A2lLayoutItemKind.DistOp, distAxis, dtype, A2lIndexMode.None, "DIRECT");
            }
            else if (TryMatchAxisPrefix(kw, "RIP_ADDR_"u8, allowW: true, out A2lLayoutAxis ripAxis))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "position", out uint pos)
                    || !ReadDataType(ref lexer, tok.Line, out A2lDataType dtype))
                    return null;
                parsedItem = new A2lLayoutItem(pos, A2lLayoutItemKind.RipAddr, ripAxis, dtype, A2lIndexMode.None, "DIRECT");
            }
            else if (TryMatchAxisPrefix(kw, "AXIS_RESCALE_"u8, allowW: false, out A2lLayoutAxis resAxis))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "position", out uint pos)
                    || !ReadDataType(ref lexer, tok.Line, out A2lDataType dtype)
                    || !ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "max rescale pairs", out uint maxPairs)
                    || !ReadAxisIndexOrder(ref lexer, tok.Line, out A2lIndexMode order)
                    || !ReadWord(ref lexer, "RECORD_LAYOUT", tok.Line, "addressing", out string addr))
                    return null;
                parsedItem = new A2lLayoutItem(pos, A2lLayoutItemKind.AxisRescale, resAxis, dtype, order, addr, maxPairs);
            }
            else if (TryMatchAxisPrefix(kw, "NO_RESCALE_"u8, allowW: false, out A2lLayoutAxis noResAxis))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "position", out uint pos)
                    || !ReadDataType(ref lexer, tok.Line, out A2lDataType dtype))
                    return null;
                parsedItem = new A2lLayoutItem(pos, A2lLayoutItemKind.NoRescale, noResAxis, dtype, A2lIndexMode.None, "DIRECT");
            }
            else if (kw.SequenceEqual("IDENTIFICATION"u8))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "position", out uint pos)
                    || !ReadDataType(ref lexer, tok.Line, out A2lDataType dtype))
                    return null;
                parsedItem = new A2lLayoutItem(pos, A2lLayoutItemKind.Identification, A2lLayoutAxis.None, dtype, A2lIndexMode.None, "DIRECT");
            }
            else if (kw.SequenceEqual("RESERVED"u8))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "position", out uint pos)
                    || !ReadDataType(ref lexer, tok.Line, out A2lDataType dtype, allowDataSize: true))
                    return null;
                // RESERVED may appear at multiple distinct positions.
                items.Add(new A2lLayoutItem(pos, A2lLayoutItemKind.Reserved, A2lLayoutAxis.None, dtype, A2lIndexMode.None, "DIRECT"));
                continue;
            }
            else if (kw.SequenceEqual("STATIC_RECORD_LAYOUT"u8))
            {
                staticLayout = true;
                continue;
            }
            else if (kw.SequenceEqual("STATIC_ADDRESS_OFFSETS"u8))
            {
                staticOffsets = true;
                continue;
            }
            else if (kw.SequenceEqual("ALIGNMENT_BYTE"u8))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "alignment", out uint v)
                    || !SetOnce(ref lexer, ref alignByte, v, "ALIGNMENT_BYTE", tok.Line))
                    return null;
                continue;
            }
            else if (kw.SequenceEqual("ALIGNMENT_WORD"u8))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "alignment", out uint v)
                    || !SetOnce(ref lexer, ref alignWord, v, "ALIGNMENT_WORD", tok.Line))
                    return null;
                continue;
            }
            else if (kw.SequenceEqual("ALIGNMENT_LONG"u8))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "alignment", out uint v)
                    || !SetOnce(ref lexer, ref alignLong, v, "ALIGNMENT_LONG", tok.Line))
                    return null;
                continue;
            }
            else if (kw.SequenceEqual("ALIGNMENT_FLOAT32_IEEE"u8))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "alignment", out uint v)
                    || !SetOnce(ref lexer, ref alignFloat32, v, "ALIGNMENT_FLOAT32_IEEE", tok.Line))
                    return null;
                continue;
            }
            else if (kw.SequenceEqual("ALIGNMENT_FLOAT64_IEEE"u8))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "alignment", out uint v)
                    || !SetOnce(ref lexer, ref alignFloat64, v, "ALIGNMENT_FLOAT64_IEEE", tok.Line))
                    return null;
                continue;
            }
            else if (kw.SequenceEqual("ALIGNMENT_INT64"u8))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "alignment", out uint v)
                    || !SetOnce(ref lexer, ref alignInt64, v, "ALIGNMENT_INT64", tok.Line))
                    return null;
                continue;
            }
            else if (kw.SequenceEqual("ALIGNMENT_FLOAT16_IEEE"u8))
            {
                if (!ReadUInt32(ref lexer, "RECORD_LAYOUT", tok.Line, "alignment", out uint v)
                    || !SetOnce(ref lexer, ref alignFloat16, v, "ALIGNMENT_FLOAT16_IEEE", tok.Line))
                    return null;
                continue;
            }
            else
            {
                lexer.SetError($"line {tok.Line}: RECORD_LAYOUT {name}: keyword {tok.DecodeText()} not supported");
                return null;
            }

            A2lLayoutItem item = parsedItem.Value;
            foreach (A2lLayoutItem existing in items)
            {
                if (existing.Kind == item.Kind && existing.Axis == item.Axis)
                {
                    lexer.SetError($"line {tok.Line}: RECORD_LAYOUT {name}: {tok.DecodeText()} used twice");
                    return null;
                }
            }

            items.Add(item);
        }

        if (!lexer.HasError)
            lexer.SetError($"/begin RECORD_LAYOUT of line {startLine} never closed");
        return null;
    }

    private static A2lFunction? ParseFunction(ref A2lLexer lexer, int startLine)
    {
        if (!ReadWord(ref lexer, "FUNCTION", startLine, "function name", out string name)
            || !ReadString(ref lexer, "FUNCTION", startLine, "function description", out string longId))
        {
            return null;
        }

        var defChars = new List<string>();
        var refChars = new List<string>();
        var subFuncs = new List<string>();

        while (lexer.TryNext(out A2lToken tok))
        {
            if (tok.IsWord("/end"u8))
            {
                if (!ExpectEnd(ref lexer, tok.Line, "FUNCTION"u8, startLine))
                    return null;
                return new A2lFunction(name, longId, defChars, refChars, subFuncs, startLine);
            }

            if (tok.IsWord("/begin"u8))
            {
                if (!lexer.TryNext(out A2lToken subTok) || subTok.Kind != A2lTokenKind.Word)
                {
                    lexer.SetError($"line {tok.Line}: /begin without a block name");
                    return null;
                }

                ReadOnlySpan<byte> sub = subTok.Raw;
                if (sub.SequenceEqual("DEF_CHARACTERISTIC"u8))
                {
                    if (!ReadWordListBlock(ref lexer, "DEF_CHARACTERISTIC"u8, tok.Line, defChars))
                        return null;
                }
                else if (sub.SequenceEqual("REF_CHARACTERISTIC"u8))
                {
                    if (!ReadWordListBlock(ref lexer, "REF_CHARACTERISTIC"u8, tok.Line, refChars))
                        return null;
                }
                else if (sub.SequenceEqual("SUB_FUNCTION"u8))
                {
                    if (!ReadWordListBlock(ref lexer, "SUB_FUNCTION"u8, tok.Line, subFuncs))
                        return null;
                }
                else
                {
                    if (!lexer.SkipBlock(sub, tok.Line, currentDepth: 4))
                        return null;
                }

                continue;
            }

            if (tok.IsWord("FUNCTION_VERSION"u8))
            {
                if (!ReadString(ref lexer, "FUNCTION", tok.Line, "function version", out _))
                    return null;
            }
        }

        if (!lexer.HasError)
            lexer.SetError($"/begin FUNCTION of line {startLine} never closed");
        return null;
    }

    private static A2lGroup? ParseGroup(ref A2lLexer lexer, int startLine)
    {
        if (!ReadWord(ref lexer, "GROUP", startLine, "group name", out string name)
            || !ReadString(ref lexer, "GROUP", startLine, "group description", out string longId))
        {
            return null;
        }

        bool isRoot = false;
        var refChars = new List<string>();
        var subGroups = new List<string>();
        var funcNames = new List<string>();

        while (lexer.TryNext(out A2lToken tok))
        {
            if (tok.IsWord("/end"u8))
            {
                if (!ExpectEnd(ref lexer, tok.Line, "GROUP"u8, startLine))
                    return null;
                return new A2lGroup(name, longId, isRoot, refChars, subGroups, funcNames, startLine);
            }

            if (tok.IsWord("/begin"u8))
            {
                if (!lexer.TryNext(out A2lToken subTok) || subTok.Kind != A2lTokenKind.Word)
                {
                    lexer.SetError($"line {tok.Line}: /begin without a block name");
                    return null;
                }

                ReadOnlySpan<byte> sub = subTok.Raw;
                if (sub.SequenceEqual("REF_CHARACTERISTIC"u8))
                {
                    if (!ReadWordListBlock(ref lexer, "REF_CHARACTERISTIC"u8, tok.Line, refChars))
                        return null;
                }
                else if (sub.SequenceEqual("SUB_GROUP"u8))
                {
                    if (!ReadWordListBlock(ref lexer, "SUB_GROUP"u8, tok.Line, subGroups))
                        return null;
                }
                else if (sub.SequenceEqual("FUNCTION_LIST"u8))
                {
                    if (!ReadWordListBlock(ref lexer, "FUNCTION_LIST"u8, tok.Line, funcNames))
                        return null;
                }
                else
                {
                    if (!lexer.SkipBlock(sub, tok.Line, currentDepth: 4))
                        return null;
                }

                continue;
            }

            if (tok.IsWord("ROOT"u8))
                isRoot = true;
        }

        if (!lexer.HasError)
            lexer.SetError($"/begin GROUP of line {startLine} never closed");
        return null;
    }

    private static bool ReadWordListBlock(
        ref A2lLexer lexer,
        ReadOnlySpan<byte> blockKind,
        int startLine,
        List<string> destination)
    {
        while (lexer.TryNext(out A2lToken tok))
        {
            if (tok.IsWord("/end"u8))
                return ExpectEnd(ref lexer, tok.Line, blockKind, startLine);

            if (tok.IsWord("/begin"u8))
            {
                if (!lexer.TryNext(out A2lToken subTok) || subTok.Kind != A2lTokenKind.Word)
                {
                    lexer.SetError($"line {tok.Line}: /begin without a block name");
                    return false;
                }

                if (!lexer.SkipBlock(subTok.Raw, tok.Line, currentDepth: 5))
                    return false;
                continue;
            }

            if (tok.Kind == A2lTokenKind.Word)
                destination.Add(tok.DecodeText());
        }

        if (!lexer.HasError)
            lexer.SetError($"/begin {Encoding.ASCII.GetString(blockKind)} of line {startLine} never closed");
        return false;
    }

    // Primitive token readers and validators

    private static bool ExpectEnd(ref A2lLexer lexer, int endLine, ReadOnlySpan<byte> expectedKind, int openLine)
    {
        if (!lexer.TryNext(out A2lToken kindTok) || kindTok.Kind != A2lTokenKind.Word)
        {
            if (!lexer.HasError)
                lexer.SetError($"line {endLine}: /end without a block name");
            return false;
        }

        if (!kindTok.Raw.SequenceEqual(expectedKind))
        {
            lexer.SetError($"line {endLine}: /end {kindTok.DecodeText()} closes /begin {Encoding.ASCII.GetString(expectedKind)} of line {openLine}");
            return false;
        }

        return true;
    }

    private static bool ReadWord(ref A2lLexer lexer, string block, int blockLine, string what, out string value)
    {
        value = string.Empty;
        if (!lexer.TryNext(out A2lToken tok))
        {
            if (!lexer.HasError)
                lexer.SetError($"{block} of line {blockLine}: missing {what}");
            return false;
        }

        if (tok.Kind != A2lTokenKind.Word)
        {
            lexer.SetError($"line {tok.Line}: expected {what} in {block}, found a string");
            return false;
        }

        value = tok.DecodeText();
        return true;
    }

    private static bool ReadString(ref A2lLexer lexer, string block, int blockLine, string what, out string value)
    {
        value = string.Empty;
        if (!lexer.TryNext(out A2lToken tok))
        {
            if (!lexer.HasError)
                lexer.SetError($"{block} of line {blockLine}: missing {what}");
            return false;
        }

        if (tok.Kind != A2lTokenKind.String)
        {
            lexer.SetError($"line {tok.Line}: expected string {what} in {block}, found {tok.DecodeText()}");
            return false;
        }

        value = tok.DecodeText();
        return true;
    }

    private static bool ReadWordOrString(ref A2lLexer lexer, string block, int blockLine, string what, out string value)
    {
        value = string.Empty;
        if (!lexer.TryNext(out A2lToken tok))
        {
            if (!lexer.HasError)
                lexer.SetError($"{block} of line {blockLine}: missing {what}");
            return false;
        }

        value = tok.DecodeText();
        return true;
    }

    private static bool ReadUInt32(ref A2lLexer lexer, string block, int blockLine, string what, out uint value)
    {
        value = 0;
        if (!lexer.TryNext(out A2lToken tok))
        {
            if (!lexer.HasError)
                lexer.SetError($"{block} of line {blockLine}: missing {what}");
            return false;
        }

        if (tok.Kind != A2lTokenKind.Word || !A2lNumbers.TryParseUInt32(tok.Raw, out value))
        {
            lexer.SetError($"line {tok.Line}: {what}: invalid unsigned 32-bit integer '{tok.DecodeText()}'");
            return false;
        }

        return true;
    }

    private static bool ReadUInt64(ref A2lLexer lexer, string block, int blockLine, string what, out ulong value)
    {
        value = 0;
        if (!lexer.TryNext(out A2lToken tok))
        {
            if (!lexer.HasError)
                lexer.SetError($"{block} of line {blockLine}: missing {what}");
            return false;
        }

        if (tok.Kind != A2lTokenKind.Word || !A2lNumbers.TryParseUInt64(tok.Raw, out value))
        {
            lexer.SetError($"line {tok.Line}: {what}: invalid unsigned 64-bit integer '{tok.DecodeText()}'");
            return false;
        }

        return true;
    }

    private static bool ReadInt32(ref A2lLexer lexer, string block, int blockLine, string what, out int value)
    {
        value = 0;
        if (!lexer.TryNext(out A2lToken tok))
        {
            if (!lexer.HasError)
                lexer.SetError($"{block} of line {blockLine}: missing {what}");
            return false;
        }

        if (tok.Kind != A2lTokenKind.Word || !A2lNumbers.TryParseInt32(tok.Raw, out value))
        {
            lexer.SetError($"line {tok.Line}: {what}: invalid signed 32-bit integer '{tok.DecodeText()}'");
            return false;
        }

        return true;
    }

    private static bool ReadInt64(ref A2lLexer lexer, string block, int blockLine, string what, out long value)
    {
        value = 0;
        if (!lexer.TryNext(out A2lToken tok))
        {
            if (!lexer.HasError)
                lexer.SetError($"{block} of line {blockLine}: missing {what}");
            return false;
        }

        if (tok.Kind != A2lTokenKind.Word || !A2lNumbers.TryParseInt64(tok.Raw, out value))
        {
            lexer.SetError($"line {tok.Line}: {what}: invalid integer '{tok.DecodeText()}'");
            return false;
        }

        return true;
    }

    private static bool ReadDouble(ref A2lLexer lexer, string block, int blockLine, string what, out double value)
    {
        value = 0;
        if (!lexer.TryNext(out A2lToken tok))
        {
            if (!lexer.HasError)
                lexer.SetError($"{block} of line {blockLine}: missing {what}");
            return false;
        }

        if (tok.Kind != A2lTokenKind.Word || !A2lNumbers.TryParseDouble(tok.Raw, out value))
        {
            lexer.SetError($"line {tok.Line}: {what}: invalid finite number '{tok.DecodeText()}'");
            return false;
        }

        return true;
    }

    private static bool ReadDoubleWithText(
        ref A2lLexer lexer,
        string block,
        int blockLine,
        string what,
        out double value,
        out string text)
    {
        value = 0;
        text = string.Empty;
        if (!lexer.TryNext(out A2lToken tok))
        {
            if (!lexer.HasError)
                lexer.SetError($"{block} of line {blockLine}: missing {what}");
            return false;
        }

        text = tok.DecodeText();
        if (tok.Kind != A2lTokenKind.Word || !A2lNumbers.TryParseDouble(tok.Raw, out value))
        {
            lexer.SetError($"line {tok.Line}: {what}: invalid finite number '{text}'");
            return false;
        }

        return true;
    }

    private static bool ReadByteOrder(ref A2lLexer lexer, string block, int line, out bool isBigEndian)
    {
        isBigEndian = false;
        if (!lexer.TryNext(out A2lToken tok) || tok.Kind != A2lTokenKind.Word)
        {
            if (!lexer.HasError)
                lexer.SetError($"line {line}: expected byte order in {block}");
            return false;
        }

        ReadOnlySpan<byte> w = tok.Raw;
        if (w.SequenceEqual("MSB_LAST"u8) || w.SequenceEqual("LITTLE_ENDIAN"u8))
        {
            isBigEndian = false;
            return true;
        }

        if (w.SequenceEqual("MSB_FIRST"u8) || w.SequenceEqual("BIG_ENDIAN"u8))
        {
            isBigEndian = true;
            return true;
        }

        lexer.SetError($"line {tok.Line}: byte order {tok.DecodeText()} unknown");
        return false;
    }

    private static bool ReadCalibrationBarred(ref A2lLexer lexer, int line, out bool barred)
    {
        barred = false;
        if (!lexer.TryNext(out A2lToken tok) || tok.Kind != A2lTokenKind.Word)
        {
            if (!lexer.HasError)
                lexer.SetError($"line {line}: missing CALIBRATION_ACCESS value");
            return false;
        }

        ReadOnlySpan<byte> w = tok.Raw;
        if (w.SequenceEqual("CALIBRATION"u8))
        {
            barred = false;
            return true;
        }

        if (w.SequenceEqual("NO_CALIBRATION"u8)
            || w.SequenceEqual("NOT_IN_MCD_SYSTEM"u8)
            || w.SequenceEqual("OFFLINE_CALIBRATION"u8))
        {
            barred = true;
            return true;
        }

        lexer.SetError($"line {tok.Line}: CALIBRATION_ACCESS {tok.DecodeText()} not supported");
        return false;
    }

    private static bool ReadCharKind(ref A2lLexer lexer, int blockLine, out A2lCharKind kind)
    {
        kind = default;
        if (!lexer.TryNext(out A2lToken tok) || tok.Kind != A2lTokenKind.Word)
        {
            if (!lexer.HasError)
                lexer.SetError($"CHARACTERISTIC of line {blockLine}: missing type");
            return false;
        }

        ReadOnlySpan<byte> w = tok.Raw;
        if (w.SequenceEqual("VALUE"u8)) { kind = A2lCharKind.Value; return true; }
        if (w.SequenceEqual("CURVE"u8)) { kind = A2lCharKind.Curve; return true; }
        if (w.SequenceEqual("MAP"u8)) { kind = A2lCharKind.Map; return true; }
        if (w.SequenceEqual("CUBOID"u8)) { kind = A2lCharKind.Cuboid; return true; }
        if (w.SequenceEqual("CUBE_4"u8)) { kind = A2lCharKind.Cube4; return true; }
        if (w.SequenceEqual("CUBE_5"u8)) { kind = A2lCharKind.Cube5; return true; }
        if (w.SequenceEqual("VAL_BLK"u8)) { kind = A2lCharKind.ValBlk; return true; }
        if (w.SequenceEqual("ASCII"u8)) { kind = A2lCharKind.Ascii; return true; }

        lexer.SetError($"line {tok.Line}: CHARACTERISTIC type {tok.DecodeText()} not supported");
        return false;
    }

    private static bool ReadAxisAttr(ref A2lLexer lexer, int blockLine, out A2lAxisAttr attr)
    {
        attr = default;
        if (!lexer.TryNext(out A2lToken tok) || tok.Kind != A2lTokenKind.Word)
        {
            if (!lexer.HasError)
                lexer.SetError($"AXIS_DESCR of line {blockLine}: missing axis attribute");
            return false;
        }

        ReadOnlySpan<byte> w = tok.Raw;
        if (w.SequenceEqual("STD_AXIS"u8)) { attr = A2lAxisAttr.StdAxis; return true; }
        if (w.SequenceEqual("COM_AXIS"u8)) { attr = A2lAxisAttr.ComAxis; return true; }
        if (w.SequenceEqual("FIX_AXIS"u8)) { attr = A2lAxisAttr.FixAxis; return true; }
        if (w.SequenceEqual("RES_AXIS"u8)) { attr = A2lAxisAttr.ResAxis; return true; }
        if (w.SequenceEqual("CURVE_AXIS"u8)) { attr = A2lAxisAttr.CurveAxis; return true; }

        lexer.SetError($"line {tok.Line}: axis type {tok.DecodeText()} not supported");
        return false;
    }

    private static bool ReadCompuKind(ref A2lLexer lexer, string name, int blockLine, out A2lCompuKind kind)
    {
        kind = default;
        if (!lexer.TryNext(out A2lToken tok) || tok.Kind != A2lTokenKind.Word)
        {
            if (!lexer.HasError)
                lexer.SetError($"COMPU_METHOD {name} of line {blockLine}: missing conversion type");
            return false;
        }

        ReadOnlySpan<byte> w = tok.Raw;
        if (w.SequenceEqual("IDENTICAL"u8)) { kind = A2lCompuKind.Identical; return true; }
        if (w.SequenceEqual("RAT_FUNC"u8)) { kind = A2lCompuKind.RatFunc; return true; }
        if (w.SequenceEqual("LINEAR"u8)) { kind = A2lCompuKind.Linear; return true; }
        if (w.SequenceEqual("FORM"u8)) { kind = A2lCompuKind.Form; return true; }
        if (w.SequenceEqual("TAB_INTP"u8)) { kind = A2lCompuKind.TabIntp; return true; }
        if (w.SequenceEqual("TAB_NOINTP"u8)) { kind = A2lCompuKind.TabNoIntp; return true; }
        if (w.SequenceEqual("TAB_VERB"u8)) { kind = A2lCompuKind.TabVerb; return true; }

        lexer.SetError($"line {tok.Line}: conversion type {tok.DecodeText()} of {name} not supported");
        return false;
    }

    private static bool ReadDataType(ref A2lLexer lexer, int line, out A2lDataType dtype, bool allowDataSize = false)
    {
        dtype = default;
        if (!lexer.TryNext(out A2lToken tok) || tok.Kind != A2lTokenKind.Word)
        {
            if (!lexer.HasError)
                lexer.SetError($"line {line}: missing data type");
            return false;
        }

        ReadOnlySpan<byte> w = tok.Raw;
        if (w.SequenceEqual("UBYTE"u8)) { dtype = A2lDataType.UByte; return true; }
        if (w.SequenceEqual("SBYTE"u8)) { dtype = A2lDataType.SByte; return true; }
        if (w.SequenceEqual("UWORD"u8)) { dtype = A2lDataType.UWord; return true; }
        if (w.SequenceEqual("SWORD"u8)) { dtype = A2lDataType.SWord; return true; }
        if (w.SequenceEqual("ULONG"u8)) { dtype = A2lDataType.ULong; return true; }
        if (w.SequenceEqual("SLONG"u8)) { dtype = A2lDataType.SLong; return true; }
        if (w.SequenceEqual("FLOAT32_IEEE"u8)) { dtype = A2lDataType.Float32Ieee; return true; }
        if (w.SequenceEqual("A_UINT64"u8)) { dtype = A2lDataType.AUInt64; return true; }
        if (w.SequenceEqual("A_INT64"u8)) { dtype = A2lDataType.AInt64; return true; }
        if (w.SequenceEqual("FLOAT64_IEEE"u8)) { dtype = A2lDataType.Float64Ieee; return true; }
        if (w.SequenceEqual("FLOAT16_IEEE"u8)) { dtype = A2lDataType.Float16Ieee; return true; }

        // ASAP2 RESERVED uses datasize tokens (BYTE, WORD, LONG) in place of signed/unsigned datatypes.
        if (allowDataSize)
        {
            if (w.SequenceEqual("BYTE"u8)) { dtype = A2lDataType.UByte; return true; }
            if (w.SequenceEqual("WORD"u8)) { dtype = A2lDataType.UWord; return true; }
            if (w.SequenceEqual("LONG"u8)) { dtype = A2lDataType.ULong; return true; }
        }

        lexer.SetError($"line {tok.Line}: data type {tok.DecodeText()} is not supported");
        return false;
    }

    private static bool ReadFncIndexMode(ref A2lLexer lexer, int line, out A2lIndexMode mode)
    {
        mode = default;
        if (!lexer.TryNext(out A2lToken tok) || tok.Kind != A2lTokenKind.Word)
        {
            if (!lexer.HasError)
                lexer.SetError($"line {line}: missing index mode");
            return false;
        }

        ReadOnlySpan<byte> w = tok.Raw;
        if (w.SequenceEqual("ROW_DIR"u8)) { mode = A2lIndexMode.RowDir; return true; }
        if (w.SequenceEqual("COLUMN_DIR"u8)) { mode = A2lIndexMode.ColumnDir; return true; }
        if (w.SequenceEqual("ALTERNATE_CURVES"u8)) { mode = A2lIndexMode.AlternateCurves; return true; }
        if (w.SequenceEqual("ALTERNATE_WITH_X"u8)) { mode = A2lIndexMode.AlternateWithX; return true; }
        if (w.SequenceEqual("ALTERNATE_WITH_Y"u8)) { mode = A2lIndexMode.AlternateWithY; return true; }

        lexer.SetError($"line {tok.Line}: index mode {tok.DecodeText()} not supported");
        return false;
    }

    private static bool ReadAxisIndexOrder(ref A2lLexer lexer, int line, out A2lIndexMode order)
    {
        order = default;
        if (!lexer.TryNext(out A2lToken tok) || tok.Kind != A2lTokenKind.Word)
        {
            if (!lexer.HasError)
                lexer.SetError($"line {line}: missing axis index order");
            return false;
        }

        ReadOnlySpan<byte> w = tok.Raw;
        if (w.SequenceEqual("INDEX_INCR"u8)) { order = A2lIndexMode.IndexIncr; return true; }
        if (w.SequenceEqual("INDEX_DECR"u8)) { order = A2lIndexMode.IndexDecr; return true; }

        lexer.SetError($"line {tok.Line}: axis index order {tok.DecodeText()} not supported");
        return false;
    }

    private static bool TryMatchAxisPrefix(ReadOnlySpan<byte> keyword, ReadOnlySpan<byte> prefix, bool allowW, out A2lLayoutAxis axis)
    {
        axis = A2lLayoutAxis.None;
        if (keyword.Length != prefix.Length + 1 || !keyword.StartsWith(prefix))
            return false;

        byte suffix = keyword[prefix.Length];
        axis = suffix switch
        {
            (byte)'X' => A2lLayoutAxis.X,
            (byte)'Y' => A2lLayoutAxis.Y,
            (byte)'Z' => A2lLayoutAxis.Z,
            (byte)'4' => A2lLayoutAxis.Axis4,
            (byte)'5' => A2lLayoutAxis.Axis5,
            (byte)'W' when allowW => A2lLayoutAxis.W,
            _ => A2lLayoutAxis.None,
        };

        return axis != A2lLayoutAxis.None;
    }

    private static bool SetOnce<T>(ref A2lLexer lexer, ref T? slot, T value, string keyword, int line) where T : struct
    {
        if (slot.HasValue)
        {
            lexer.SetError($"line {line}: {keyword} given twice");
            return false;
        }

        slot = value;
        return true;
    }

    private static bool SetOnceRef<T>(ref A2lLexer lexer, ref T? slot, T value, string keyword, int line) where T : class
    {
        if (slot is not null)
        {
            lexer.SetError($"line {line}: {keyword} given twice");
            return false;
        }

        slot = value;
        return true;
    }

    private static A2lParseResult Fail(ref A2lLexer lexer, string fallback) =>
        A2lParseResult.Fail(lexer.Error ?? fallback);
}
