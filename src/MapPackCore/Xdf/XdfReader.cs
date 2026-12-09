using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace MapPackCore.Xdf;

internal static class XdfReader
{
    private const uint FlagSigned = 0x01;
    private const uint FlagLittleEndian = 0x02;
    private const uint FlagColumnMajor = 0x04;
    private const uint FlagFloat = 0x0001_0000;
    private const uint KnownFlagsMask = FlagSigned | FlagLittleEndian | FlagColumnMajor | FlagFloat;
    private const int MaxXmlDepth = 64;

    private sealed record HeaderInfo(
        bool DefaultSigned,
        bool DefaultLittleEndian,
        bool DefaultFloat,
        int DefaultDecimals,
        int DefaultDisplayRadix,
        long BaseDelta,
        Dictionary<uint, string> Categories)
    {
        public bool HasPlainDefaults => !(DefaultSigned || DefaultLittleEndian || DefaultFloat);
    }

    private readonly record struct EmbeddedInfo(
        uint? RawAddress,
        long Bits,
        long Rows,
        long Cols,
        bool RowsStated,
        bool ColsStated,
        uint? Flags);

    public static ReadResult Read(ReadOnlySpan<byte> xdfBytes, int? binLength)
    {
        if (xdfBytes.IsEmpty)
            return ReadResult.Fail("The XDF input is empty.");

        if (xdfBytes.Length > Constants.MaxXdfBytes)
            return ReadResult.Fail($"The XDF file exceeds the maximum supported size of {Constants.MaxXdfBytes} bytes.");

        if (binLength is < 0)
            return ReadResult.Fail($"BIN length ({binLength.Value}) cannot be negative.");

        string text = TextEncoding.DecodeUtf8OrCp1252(xdfBytes);
        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
            };
            using var stringReader = new StringReader(text);
            using var xmlReader = XmlReader.Create(stringReader, settings);
            using var depthReader = new DepthLimitingXmlReader(xmlReader, MaxXmlDepth);
            doc = XDocument.Load(depthReader, LoadOptions.None);
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException)
        {
            return ReadResult.Fail($"This XDF file is not readable XML: {ex.Message}");
        }

        XElement? root = doc.Root;
        if (root is null || root.Name.LocalName != "XDFFORMAT")
            return ReadResult.Fail("This is not a TunerPro XDF file.");

        var packNotes = new List<string>();
        XElement? headerEl = Child(root, "XDFHEADER");

        long baseDelta = 0;
        XElement? baseOffsetEl = headerEl is not null ? Child(headerEl, "BASEOFFSET") : null;
        if (baseOffsetEl is not null)
        {
            string offsetText = baseOffsetEl.Attribute("offset")?.Value ?? "0";
            if (!TryParseSignedLong(offsetText, out long baseOffset))
                return ReadResult.Fail($"This XDF states a BASEOFFSET (\"{offsetText}\") that cannot be read.");

            bool subtract = ReadFlag(baseOffsetEl, "subtract");
            if (baseOffset == long.MinValue && subtract)
                return ReadResult.Fail($"This XDF states a BASEOFFSET (\"{offsetText}\") out of range.");

            baseDelta = subtract ? -baseOffset : baseOffset;
            if (baseDelta != 0)
            {
                string sign = baseDelta > 0 ? "+" : "-";
                ulong magnitude = baseDelta > 0 ? (ulong)baseDelta : (ulong)(-baseDelta);
                packNotes.Add($"Applied XDF BASEOFFSET ({sign}0x{magnitude:X}).");
            }
        }

        XElement? defaultsEl = headerEl is not null ? Child(headerEl, "DEFAULTS") : null;
        int defaultDecimals = 2;
        if (defaultsEl?.Attribute("sigdigits")?.Value is { } sigDigitsText)
        {
            long parsed = Atoi(sigDigitsText);
            if (parsed is >= 0 and <= 255)
                defaultDecimals = (int)parsed;
        }

        int defaultDisplayRadix = 10;
        if (defaultsEl?.Attribute("outputtype")?.Value is { } defaultOutputText &&
            Atoi(defaultOutputText) == 3)
        {
            defaultDisplayRadix = 16;
        }

        var categories = new Dictionary<uint, string>();
        if (headerEl is not null)
        {
            foreach (XElement cat in Children(headerEl, "CATEGORY"))
            {
                if (cat.Attribute("index")?.Value is { } indexText && TryParseUInt(indexText, out uint catIndex))
                    categories[catIndex] = cat.Attribute("name")?.Value ?? string.Empty;
            }
        }

        var header = new HeaderInfo(
            DefaultSigned: defaultsEl is not null && ReadFlag(defaultsEl, "signed"),
            DefaultLittleEndian: defaultsEl is not null && ReadFlag(defaultsEl, "lsbfirst"),
            DefaultFloat: defaultsEl is not null && ReadFlag(defaultsEl, "float"),
            DefaultDecimals: defaultDecimals,
            DefaultDisplayRadix: defaultDisplayRadix,
            BaseDelta: baseDelta,
            Categories: categories);

        XElement? firstRegion = headerEl is not null ? Child(headerEl, "REGION") : null;
        uint regionStart = 0;
        if (firstRegion?.Attribute("startaddress")?.Value is { } startText)
        {
            if (!TryParseUInt(startText, out regionStart))
                return ReadResult.Fail($"This XDF states a REGION startaddress (\"{startText}\") that cannot be read.");
        }

        uint? regionSize = null;
        if (firstRegion?.Attribute("size")?.Value is { } sizeText)
        {
            if (!TryParseUInt(sizeText, out uint parsedSize))
                return ReadResult.Fail($"This XDF states a BIN size (\"{sizeText}\") that cannot be read.");
            // TunerPro emits size="0x0" when no BIN size is configured; treat 0 as unspecified.
            if (parsedSize > 0)
                regionSize = parsedSize;
        }

        uint? binSize;
        if (regionStart == 0)
        {
            if (regionSize.HasValue && binLength.HasValue && binLength.Value != regionSize.Value)
            {
                return ReadResult.Fail(
                    $"The XDF is for a {regionSize.Value}-byte BIN, but this BIN is {binLength.Value} bytes.");
            }

            binSize = regionSize ?? (binLength.HasValue ? (uint)binLength.Value : null);
        }
        else
        {
            packNotes.Add(regionSize.HasValue
                ? $"XDF REGION starts at 0x{regionStart:X} (size 0x{regionSize.Value:X})."
                : $"XDF REGION starts at 0x{regionStart:X}.");

            if (baseDelta == -(long)regionStart)
            {
                if (regionSize.HasValue && binLength.HasValue && binLength.Value != regionSize.Value)
                {
                    return ReadResult.Fail(
                        $"The XDF is for a {regionSize.Value}-byte BIN, but this BIN is {binLength.Value} bytes.");
                }

                binSize = regionSize ?? (binLength.HasValue ? (uint)binLength.Value : null);
            }
            else
            {
                long? regionEnd = regionSize.HasValue ? (long)regionStart + regionSize.Value : null;
                if (regionEnd.HasValue && binLength.HasValue &&
                    binLength.Value < regionEnd.Value && binLength.Value != regionSize!.Value)
                {
                    return ReadResult.Fail(
                        $"The XDF region starts at 0x{regionStart:X} with size 0x{regionSize.Value:X}, which does not fit this {binLength.Value}-byte BIN.");
                }

                if (binLength.HasValue)
                    binSize = (uint)binLength.Value;
                else if (regionEnd is <= uint.MaxValue)
                    binSize = (uint)regionEnd.Value;
                else
                    binSize = null;
            }
        }

        var maps = new List<MapEntry>();
        var skipped = new List<SkippedItem>();
        var otherItems = new Dictionary<string, int>(StringComparer.Ordinal);
        int itemIndex = 0;

        foreach (XElement element in root.Elements())
        {
            string tag = element.Name.LocalName;
            if (tag == "XDFHEADER")
                continue;

            if (tag is not ("XDFCONSTANT" or "XDFTABLE"))
            {
                otherItems[tag] = otherItems.TryGetValue(tag, out int existing) ? existing + 1 : 1;
                continue;
            }

            if (itemIndex >= Constants.MaxRecords)
            {
                return ReadResult.Fail($"This XDF exceeds the maximum supported item count ({Constants.MaxRecords}).");
            }

            MapEntry? parsed = tag == "XDFCONSTANT"
                ? ParseConstant(element, itemIndex, header, binSize, out string? reason)
                : ParseTable(element, itemIndex, header, binSize, out reason);

            if (parsed is not null)
            {
                maps.Add(parsed);
            }
            else
            {
                skipped.Add(new SkippedItem(itemIndex, ChildText(element, "title"), reason ?? "unsupported item"));
            }

            itemIndex++;
        }

        if (otherItems.Count > 0)
        {
            int totalOther = otherItems.Values.Sum();
            string breakdown = string.Join(", ", otherItems.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}: {kv.Value}"));
            packNotes.Add($"Ignored {totalOther} non-map XDF item(s) ({breakdown}).");
        }

        string version = root.Attribute("version")?.Value ?? string.Empty;
        string formatDetail = string.IsNullOrWhiteSpace(version) ? "XDF" : $"XDF {version}";

        var pack = new MapPack
        {
            SourceFormat = MapFormat.Xdf,
            FormatDetail = formatDetail,
            BinSize = binSize,
            Maps = maps,
            Skipped = skipped,
            Notes = packNotes,
            TotalItemsSeen = itemIndex,
            OtherItems = otherItems,
        };

        return ReadResult.Ok(pack);
    }

    private static MapEntry? ParseConstant(
        XElement node,
        int index,
        HeaderInfo header,
        uint? binSize,
        out string? error)
    {
        var (title, description, folder) = ReadItemHead(node, header);
        XElement? embeddedEl = Child(node, "EMBEDDEDDATA");
        if (embeddedEl is null)
        {
            error = "it has no EMBEDDEDDATA element";
            return null;
        }

        if (!TryReadEmbedded(embeddedEl, out EmbeddedInfo embedded, out error))
            return null;

        if (embedded.RawAddress is null)
        {
            error = "it has no address";
            return null;
        }

        if (!TryAdjustOffset(embedded.RawAddress.Value, header.BaseDelta, out int offset, out error))
            return null;

        if (!TryValidateCount(embedded.Rows, "row", out int rows, out error) ||
            !TryValidateCount(embedded.Cols, "column", out int cols, out error))
        {
            return null;
        }

        if (rows != 1 || cols != 1)
        {
            error = "a constant has more than one cell";
            return null;
        }

        if (!TryDecodeCell(embedded, header, out CellType cell, out bool signed, out _, out error))
            return null;

        if (!CheckFits(offset, cell.ByteSize(), binSize, out error))
            return null;

        if (!TryReadMath(node, cell, signed, out LinearScale scale, out error))
            return null;

        var (min, max) = ReadLimits(node, "rangelow", "rangehigh");

        error = null;
        return new MapEntry
        {
            Index = index,
            Name = title,
            Description = description,
            Folder = folder,
            Shape = Shape.Scalar,
            Offset = offset,
            Rows = 1,
            Cols = 1,
            ColumnMajor = false,
            Cell = cell,
            Signed = signed,
            Scale = scale,
            Unit = ChildText(node, "units"),
            Decimals = ReadDecimals(node, header),
            DisplayRadix = ReadDisplayRadix(node, header),
            Min = min,
            Max = max,
        };
    }

    private static MapEntry? ParseTable(
        XElement node,
        int index,
        HeaderInfo header,
        uint? binSize,
        out string? error)
    {
        var (title, description, folder) = ReadItemHead(node, header);
        var axes = Children(node, "XDFAXIS").ToList();
        XElement? zNode = axes.FirstOrDefault(a => a.Attribute("id")?.Value == "z");
        if (zNode is null)
        {
            error = "it has no z axis";
            return null;
        }

        XElement? embeddedEl = Child(zNode, "EMBEDDEDDATA");
        if (embeddedEl is null)
        {
            error = "it has no EMBEDDEDDATA element";
            return null;
        }

        if (!TryReadEmbedded(embeddedEl, out EmbeddedInfo embedded, out error))
            return null;

        if (embedded.RawAddress is null)
        {
            error = "it has no address";
            return null;
        }

        if (!TryAdjustOffset(embedded.RawAddress.Value, header.BaseDelta, out int offset, out error))
            return null;

        if (!TryValidateCount(embedded.Rows, "row", out int rows, out error) ||
            !TryValidateCount(embedded.Cols, "column", out int cols, out error))
        {
            return null;
        }

        if (!TryDecodeCell(embedded, header, out CellType cell, out bool signed, out bool columnMajor, out error))
            return null;

        long byteSize = (long)rows * cols * cell.ByteSize();
        if (!CheckFits(offset, byteSize, binSize, out error))
            return null;

        if (!TryReadMath(zNode, cell, signed, out LinearScale scale, out error))
            return null;

        XElement? xNode = axes.FirstOrDefault(a => a.Attribute("id")?.Value == "x");
        XElement? yNode = axes.FirstOrDefault(a => a.Attribute("id")?.Value == "y");

        if (!TryReadAxis(xNode, "x", cols, header, binSize, out Axis? xAxis, out error) ||
            !TryReadAxis(yNode, "y", rows, header, binSize, out Axis? yAxis, out error))
        {
            return null;
        }

        var (min, max) = ReadLimits(zNode, "min", "max");
        Shape shape = MapEntry.TableShape(rows, columnMajor, yAxis);

        error = null;
        return new MapEntry
        {
            Index = index,
            Name = title,
            Description = description,
            Folder = folder,
            Shape = shape,
            Offset = offset,
            Rows = rows,
            Cols = cols,
            ColumnMajor = columnMajor,
            Cell = cell,
            Signed = signed,
            Scale = scale,
            Unit = ChildText(zNode, "units"),
            Decimals = ReadDecimals(zNode, header),
            DisplayRadix = ReadDisplayRadix(zNode, header),
            Min = min,
            Max = max,
            X = xAxis,
            Y = yAxis,
        };
    }

    private static bool TryReadAxis(
        XElement? node,
        string axisId,
        int expectedCount,
        HeaderInfo header,
        uint? binSize,
        out Axis? axis,
        out string? error)
    {
        if (node is null)
        {
            axis = new IndexAxis(expectedCount);
            error = null;
            return true;
        }

        string id = node.Attribute("id")?.Value ?? axisId;

        if (Child(node, "DALINK")?.Attribute("index")?.Value is { } daIndex && Atoi(daIndex) != 0)
        {
            axis = null;
            error = $"axis {id} is linked to another item, which is not supported";
            return false;
        }

        XElement? embedInfo = Child(node, "embedinfo");
        if (embedInfo is not null &&
            ((embedInfo.Attribute("type")?.Value is { } embedType && embedType != "1") ||
             embedInfo.Attribute("linkobjid") is not null))
        {
            axis = null;
            error = $"axis {id} takes its values from another item, which is not supported";
            return false;
        }

        long? stated = Child(node, "indexcount")?.Value is { } countText ? Atoi(countText) : null;
        string unit = ChildText(node, "units");

        XElement? embeddedEl = Child(node, "EMBEDDEDDATA");
        if (embeddedEl is not null)
        {
            if (!TryReadEmbedded(embeddedEl, out EmbeddedInfo embedded, out error))
            {
                axis = null;
                return false;
            }

            if (embedded.RawAddress is { } rawAxisAddr)
            {
                if (!TryDecodeCell(embedded, header, out CellType cell, out bool signed, out _, out string? cellErr))
                {
                    axis = null;
                    error = $"axis {id}: {cellErr}";
                    return false;
                }

                if (embedded.ColsStated && embedded.RowsStated && embedded.Rows != 1 && !(embedded.Cols == 1 && embedded.Rows > 1))
                {
                    axis = null;
                    error = $"axis {id} is stated as {embedded.Rows} rows of {embedded.Cols} points, not one line of points";
                    return false;
                }

                long? inPlace = (embedded.ColsStated && embedded.Cols == 1 && embedded.RowsStated && embedded.Rows > 1)
                    ? embedded.Rows
                    : embedded.ColsStated
                        ? embedded.Cols
                        : embedded.RowsStated && embedded.Rows != 1
                            ? embedded.Rows
                            : null;

                long rawPoints;
                if (stated.HasValue && inPlace.HasValue && stated.Value != inPlace.Value)
                {
                    axis = null;
                    error = $"axis {id} states two different sizes";
                    return false;
                }

                rawPoints = stated ?? inPlace ?? 1;
                if (!TryValidateCount(rawPoints, $"axis {id} point", out int pointCount, out error))
                {
                    axis = null;
                    return false;
                }

                if (pointCount != expectedCount)
                {
                    axis = null;
                    error = $"axis {id} has {pointCount} points for {expectedCount} cells";
                    return false;
                }

                if (!TryAdjustOffset(rawAxisAddr, header.BaseDelta, out int axisOffset, out string? offsetErr))
                {
                    axis = null;
                    error = $"axis {id}: {offsetErr}";
                    return false;
                }

                long axisBytes = (long)pointCount * cell.ByteSize();
                if (!CheckFits(axisOffset, axisBytes, binSize, out string? boundsErr))
                {
                    axis = null;
                    error = $"axis {id}: {boundsErr}";
                    return false;
                }

                if (!TryReadMath(node, cell, signed, out LinearScale scale, out string? mathErr))
                {
                    axis = null;
                    error = $"axis {id}: {mathErr}";
                    return false;
                }

                axis = new DataAxis(
                    offset: axisOffset,
                    cell: cell,
                    signed: signed,
                    count: pointCount,
                    scale: scale,
                    unit: unit,
                    decimals: ReadDecimals(node, header));
                error = null;
                return true;
            }
        }

        var labels = new List<(long Index, string Value)>();
        foreach (XElement labelEl in Children(node, "LABEL"))
        {
            string? idxText = labelEl.Attribute("index")?.Value;
            if (idxText is null)
            {
                axis = null;
                error = $"axis {id} has a label with no index";
                return false;
            }

            if (!TryParseUInt(idxText, out uint labelIdx))
            {
                axis = null;
                error = $"axis {id} has a label index \"{idxText}\" that cannot be read";
                return false;
            }

            labels.Add((labelIdx, labelEl.Attribute("value")?.Value ?? string.Empty));
        }

        labels.Sort((a, b) => a.Index.CompareTo(b.Index));
        for (int k = 0; k < labels.Count; k++)
        {
            if (labels[k].Index != k)
            {
                axis = null;
                error = $"axis {id} has label indexes that repeat or skip a point";
                return false;
            }
        }

        long rawLabelCount = stated ?? labels.Count;
        if (!TryValidateCount(rawLabelCount, $"axis {id} point", out int count, out error))
        {
            axis = null;
            return false;
        }

        if (count != expectedCount)
        {
            axis = null;
            error = $"axis {id} has {count} points for {expectedCount} cells";
            return false;
        }

        if (labels.Count == 0)
        {
            LinearScale? indexScale = null;
            XElement? mathEl = Child(node, "MATH");
            if (mathEl is not null)
            {
                if (!TryReadLinearMathUnbounded(mathEl, out LinearScale parsedScale, out string? mathErr))
                {
                    axis = null;
                    error = $"axis {id}: {mathErr}";
                    return false;
                }

                if (parsedScale != LinearScale.Identity)
                    indexScale = parsedScale;
            }

            int decimals = Child(node, "decimalpl") is not null ? ReadDecimals(node, header) : 0;
            axis = new IndexAxis(expectedCount, indexScale, unit, decimals);
            error = null;
            return true;
        }

        if (labels.Count < expectedCount)
        {
            axis = null;
            error = $"axis {id} provides {labels.Count} labels for {expectedCount} points";
            return false;
        }

        var texts = new string[expectedCount];
        bool plainIndex = true;
        var numeric = new double[expectedCount];
        bool allNumeric = true;

        for (int i = 0; i < expectedCount; i++)
        {
            string value = labels[i].Value;
            texts[i] = value;

            if (plainIndex && value != i.ToString(CultureInfo.InvariantCulture))
                plainIndex = false;

            if (allNumeric)
            {
                if (double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedNum) &&
                    double.IsFinite(parsedNum))
                {
                    numeric[i] = parsedNum;
                }
                else
                {
                    allNumeric = false;
                }
            }
        }

        if (plainIndex && string.IsNullOrEmpty(unit))
        {
            axis = new IndexAxis(expectedCount);
        }
        else
        {
            axis = new LabelAxis(texts, unit, allNumeric ? numeric : null);
        }

        error = null;
        return true;
    }

    private static (string Title, string Description, string? Folder) ReadItemHead(XElement node, HeaderInfo header)
    {
        string? folder = null;
        if (Child(node, "CATEGORYMEM")?.Attribute("category")?.Value is { } catText &&
            TryParseUInt(catText, out uint catNum) &&
            catNum > 0 &&
            header.Categories.TryGetValue(catNum - 1, out string? catName))
        {
            folder = catName;
        }

        return (ChildText(node, "title"), ChildText(node, "description"), folder);
    }

    private static bool TryReadEmbedded(XElement node, out EmbeddedInfo info, out string? error)
    {
        long sizeBits = node.Attribute("mmedelementsizebits")?.Value is { } bitsText ? Atoi(bitsText) : 0;
        bool hasAddress = node.Attribute("mmedaddress") is not null;

        ReadOnlySpan<string> strideAttrs = ["mmedmajorstridebits", "mmedminorstridebits", "mmedstartbit"];
        foreach (string strideAttr in strideAttrs)
        {
            if (node.Attribute(strideAttr)?.Value is { } strideVal && hasAddress)
            {
                long stride = Atoi(strideVal);
                bool isContiguousMajor = strideAttr == "mmedmajorstridebits" && stride == sizeBits && sizeBits > 0;
                if (stride != 0 && !isContiguousMajor)
                {
                    info = default;
                    error = $"it uses {strideAttr} = {strideVal}, which is not supported";
                    return false;
                }
            }
        }

        uint? flags = null;
        if (node.Attribute("mmedtypeflags")?.Value is { } flagsText)
        {
            if (!TryParseUInt(flagsText, out uint parsedFlags))
            {
                info = default;
                error = $"its cell flags \"{flagsText}\" cannot be read";
                return false;
            }
            flags = parsedFlags;
        }

        uint? address = null;
        if (node.Attribute("mmedaddress")?.Value is { } addrText)
        {
            if (!TryParseUInt(addrText, out uint parsedAddr))
            {
                info = default;
                error = $"its address \"{addrText}\" cannot be read";
                return false;
            }
            address = parsedAddr;
        }

        info = new EmbeddedInfo(
            RawAddress: address,
            Bits: sizeBits,
            Rows: node.Attribute("mmedrowcount")?.Value is { } rowsText ? Atoi(rowsText) : 1,
            Cols: node.Attribute("mmedcolcount")?.Value is { } colsText ? Atoi(colsText) : 1,
            RowsStated: node.Attribute("mmedrowcount") is not null,
            ColsStated: node.Attribute("mmedcolcount") is not null,
            Flags: flags);
        error = null;
        return true;
    }

    private static bool TryDecodeCell(
        EmbeddedInfo embedded,
        HeaderInfo header,
        out CellType cell,
        out bool signed,
        out bool columnMajor,
        out string? error)
    {
        uint flags;
        if (embedded.Flags.HasValue)
        {
            flags = embedded.Flags.Value;
        }
        else if (header.HasPlainDefaults)
        {
            flags = 0;
        }
        else
        {
            cell = default;
            signed = false;
            columnMajor = false;
            error = "its cell flags are omitted while file defaults are non-plain";
            return false;
        }

        if ((flags & ~KnownFlagsMask) != 0)
        {
            cell = default;
            signed = false;
            columnMajor = false;
            error = $"its cell flags 0x{flags:X} contain unsupported bits";
            return false;
        }

        bool isFloat = (flags & FlagFloat) != 0;
        bool isLittleEndian = (flags & FlagLittleEndian) != 0;
        signed = (flags & FlagSigned) != 0;
        columnMajor = (flags & FlagColumnMajor) != 0;

        if (isFloat)
        {
            if (embedded.Bits == 32)
            {
                cell = isLittleEndian ? CellType.F32Lo : CellType.F32Hi;
                error = null;
                return true;
            }

            cell = default;
            error = $"its floating-point cell size {embedded.Bits} bits is not supported";
            return false;
        }

        switch (embedded.Bits)
        {
            case 8:
                cell = CellType.U8;
                error = null;
                return true;
            case 16:
                cell = isLittleEndian ? CellType.U16Lo : CellType.U16Hi;
                error = null;
                return true;
            case 32:
                cell = isLittleEndian ? CellType.U32Lo : CellType.U32Hi;
                error = null;
                return true;
            default:
                cell = default;
                error = $"its cell size {embedded.Bits} bits is not supported";
                return false;
        }
    }

    private static bool TryReadMath(
        XElement node,
        CellType cell,
        bool signed,
        out LinearScale scale,
        out string? error)
    {
        XElement? mathEl = Child(node, "MATH");
        if (mathEl is null)
        {
            scale = LinearScale.Identity;
            error = null;
            return true;
        }

        if (!TryReadLinearMathUnbounded(mathEl, out scale, out error))
            return false;

        if (!scale.HasFiniteRange(cell, signed))
        {
            error = "its scale produces limits too large to represent";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryReadLinearMathUnbounded(XElement mathEl, out LinearScale scale, out string? error)
    {
        foreach (XElement varEl in Children(mathEl, "VAR"))
        {
            if (varEl.Attribute("id")?.Value != "X" || varEl.Attributes().Count() != 1)
            {
                scale = default;
                error = "its formula uses another variable or link, which is not supported";
                return false;
            }
        }

        string equation = mathEl.Attribute("equation")?.Value ?? "X";
        LinearScale? parsed = FormulaParser.TryParse(equation, out error);
        if (parsed is null)
        {
            scale = default;
            return false;
        }

        scale = parsed.Value;
        return true;
    }

    private static bool TryAdjustOffset(uint rawAddress, long baseDelta, out int offset, out string? error)
    {
        long adjusted = rawAddress + baseDelta;
        if (adjusted < 0 || adjusted > int.MaxValue)
        {
            offset = 0;
            error = $"address 0x{rawAddress:X} becomes out of range ({adjusted}) after BASEOFFSET";
            return false;
        }

        offset = (int)adjusted;
        error = null;
        return true;
    }

    private static bool CheckFits(int offset, long size, uint? binSize, out string? error)
    {
        if (binSize.HasValue && (long)offset + size > binSize.Value)
        {
            error = $"it lies outside the {binSize.Value}-byte BIN";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryValidateCount(long value, string what, out int count, out string? error)
    {
        if (value < 1)
        {
            count = 0;
            error = $"its {what} count is {value}";
            return false;
        }

        if (value > Constants.MaxAxisPoints)
        {
            count = 0;
            error = $"its {what} count is {value}, more than {Constants.MaxAxisPoints} on one axis";
            return false;
        }

        count = (int)value;
        error = null;
        return true;
    }

    private static int ReadDecimals(XElement node, HeaderInfo header)
    {
        if (Child(node, "decimalpl")?.Value is { } text &&
            int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int decimals) &&
            decimals is >= 0 and <= 255)
        {
            return decimals;
        }

        return header.DefaultDecimals;
    }

    private static int ReadDisplayRadix(XElement node, HeaderInfo header)
    {
        if (Child(node, "outputtype")?.Value is { } text &&
            int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int outputType))
        {
            return outputType == 3 ? 16 : 10;
        }

        return header.DefaultDisplayRadix;
    }

    private static (double? Min, double? Max) ReadLimits(XElement node, string lowTag, string highTag)
    {
        string? lowText = Child(node, lowTag)?.Value;
        string? highText = Child(node, highTag)?.Value;
        if (lowText is not null &&
            highText is not null &&
            double.TryParse(lowText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double lo) &&
            double.TryParse(highText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double hi) &&
            double.IsFinite(lo) &&
            double.IsFinite(hi) &&
            lo <= hi)
        {
            return (lo, hi);
        }

        return (null, null);
    }

    private static bool ReadFlag(XElement node, string attributeName) =>
        node.Attribute(attributeName)?.Value is { } val && Atoi(val) != 0;

    private static XElement? Child(XElement parent, string localName)
    {
        foreach (XElement child in parent.Elements())
        {
            if (child.Name.LocalName == localName)
                return child;
        }
        return null;
    }

    private static IEnumerable<XElement> Children(XElement parent, string localName)
    {
        foreach (XElement child in parent.Elements())
        {
            if (child.Name.LocalName == localName)
                yield return child;
        }
    }

    private static string ChildText(XElement parent, string localName) =>
        Child(parent, localName)?.Value ?? string.Empty;

    /// <summary>C-style atoi matching TunerPro's size/count parsing: optional spaces, optional sign, ASCII digits.</summary>
    internal static long Atoi(string text)
    {
        ReadOnlySpan<char> span = text.AsSpan().TrimStart();
        if (span.IsEmpty)
            return 0;

        bool negative = false;
        if (span[0] == '-')
        {
            negative = true;
            span = span[1..];
        }
        else if (span[0] == '+')
        {
            span = span[1..];
        }

        int i = 0;
        while (i < span.Length && span[i] == '0')
            i++;

        int start = i;
        while (i < span.Length && char.IsAsciiDigit(span[i]) && i - start < 18)
            i++;

        ReadOnlySpan<char> digits = span[start..i];
        if (digits.IsEmpty)
            return 0;

        long value = long.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
        return negative ? -value : value;
    }

    /// <summary>Parses hex ("0x...") or plain decimal (rejecting ambiguous leading-zero octal).</summary>
    internal static bool TryParseUInt(string text, out uint value)
    {
        ReadOnlySpan<char> span = text.AsSpan().Trim();
        if (span.IsEmpty)
        {
            value = 0;
            return false;
        }

        if (span.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> hex = span[2..];
            if (hex.IsEmpty || !AllAsciiHex(hex))
            {
                value = 0;
                return false;
            }

            return uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        }

        if (span.Length > 1 && span[0] == '0')
        {
            value = 0;
            return false;
        }

        if (!AllAsciiDigits(span))
        {
            value = 0;
            return false;
        }

        return uint.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    internal static bool TryParseSignedLong(string text, out long value)
    {
        ReadOnlySpan<char> span = text.AsSpan().Trim();
        if (span.IsEmpty)
        {
            value = 0;
            return false;
        }

        bool negative = false;
        if (span[0] == '-')
        {
            negative = true;
            span = span[1..];
        }
        else if (span[0] == '+')
        {
            span = span[1..];
        }

        if (span.IsEmpty)
        {
            value = 0;
            return false;
        }

        ulong magnitude;
        if (span.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> hex = span[2..];
            if (hex.IsEmpty || !AllAsciiHex(hex) ||
                !ulong.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out magnitude))
            {
                value = 0;
                return false;
            }
        }
        else
        {
            if (span.Length > 1 && span[0] == '0')
            {
                value = 0;
                return false;
            }

            if (!AllAsciiDigits(span) ||
                !ulong.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out magnitude))
            {
                value = 0;
                return false;
            }
        }

        if (negative)
        {
            if (magnitude > (ulong)long.MaxValue + 1UL)
            {
                value = 0;
                return false;
            }

            value = magnitude == (ulong)long.MaxValue + 1UL ? long.MinValue : -(long)magnitude;
            return true;
        }

        if (magnitude > long.MaxValue)
        {
            value = 0;
            return false;
        }

        value = (long)magnitude;
        return true;
    }

    private static bool AllAsciiDigits(ReadOnlySpan<char> span)
    {
        foreach (char c in span)
        {
            if (!char.IsAsciiDigit(c))
                return false;
        }
        return true;
    }

    private static bool AllAsciiHex(ReadOnlySpan<char> span)
    {
        foreach (char c in span)
        {
            if (!char.IsAsciiHexDigit(c))
                return false;
        }
        return true;
    }

    // Caps element nesting depth during XDocument.Load to prevent recursive stack overflow in XElement.Value.
    private sealed class DepthLimitingXmlReader(XmlReader inner, int maxDepth) : XmlReader
    {
        public override int AttributeCount => inner.AttributeCount;
        public override string BaseURI => inner.BaseURI;
        public override int Depth => inner.Depth;
        public override bool EOF => inner.EOF;
        public override bool HasValue => inner.HasValue;
        public override bool IsDefault => inner.IsDefault;
        public override bool IsEmptyElement => inner.IsEmptyElement;
        public override string LocalName => inner.LocalName;
        public override string NamespaceURI => inner.NamespaceURI;
        public override XmlNameTable NameTable => inner.NameTable;
        public override XmlNodeType NodeType => inner.NodeType;
        public override string Prefix => inner.Prefix;
        public override char QuoteChar => inner.QuoteChar;
        public override ReadState ReadState => inner.ReadState;
        public override XmlReaderSettings? Settings => inner.Settings;
        public override string Value => inner.Value;
        public override string XmlLang => inner.XmlLang;
        public override XmlSpace XmlSpace => inner.XmlSpace;
        public override bool CanResolveEntity => inner.CanResolveEntity;

        public override string GetAttribute(int i) => inner.GetAttribute(i);
        public override string? GetAttribute(string name) => inner.GetAttribute(name);
        public override string? GetAttribute(string name, string? namespaceURI) => inner.GetAttribute(name, namespaceURI);
        public override string? LookupNamespace(string prefix) => inner.LookupNamespace(prefix);
        public override void MoveToAttribute(int i) => inner.MoveToAttribute(i);
        public override bool MoveToAttribute(string name) => inner.MoveToAttribute(name);
        public override bool MoveToAttribute(string name, string? namespaceURI) => inner.MoveToAttribute(name, namespaceURI);
        public override bool MoveToElement() => inner.MoveToElement();
        public override bool MoveToFirstAttribute() => inner.MoveToFirstAttribute();
        public override bool MoveToNextAttribute() => inner.MoveToNextAttribute();
        public override bool ReadAttributeValue() => inner.ReadAttributeValue();
        public override void ResolveEntity() => inner.ResolveEntity();

        public override bool Read()
        {
            if (!inner.Read())
                return false;

            if (inner.Depth > maxDepth)
                throw new XmlException($"XML nesting depth exceeds the maximum supported limit of {maxDepth}.");

            return true;
        }
    }
}
