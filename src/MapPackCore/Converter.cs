using System.Security.Cryptography;
using MapPackCore.Xdf;

namespace MapPackCore;

/// <summary>Unified entry point for format detection and 4-way map-pack conversion.</summary>
public static class Converter
{
    private static readonly byte[] WinOlsHeader = [0x0B, 0x00, 0x00, 0x00, .. "WinOLS File\0"u8];

    /// <summary>Detects a map-pack format from file content first, falling back to file extension.</summary>
    public static MapFormat? DetectFormat(string? path, ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(WinOlsHeader))
            return MapFormat.Kp;

        var trimmed = TrimUtf8BomAndWhitespace(bytes);
        if (trimmed.StartsWith("<XDFFORMAT"u8) || trimmed.StartsWith("<?xml"u8) || trimmed.StartsWith("<!--"u8))
            return MapFormat.Xdf;

        if (trimmed.StartsWith("ASAP2_VERSION"u8) ||
            trimmed.StartsWith("A2ML_VERSION"u8) ||
            trimmed.StartsWith("/begin"u8) ||
            trimmed.StartsWith("/*"u8) ||
            trimmed.StartsWith("//"u8))
        {
            return MapFormat.A2l;
        }

        if (!string.IsNullOrWhiteSpace(path))
        {
            return Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".a2l" => MapFormat.A2l,
                ".kp" => MapFormat.Kp,
                ".xdf" => MapFormat.Xdf,
                _ => null,
            };
        }

        return null;
    }

    /// <summary>
    /// Converts a map pack in memory across the four supported directions:
    /// A2L -> XDF, A2L -> KP (292), KP -> XDF, and XDF -> KP (292).
    /// </summary>
    public static ConversionResult Convert(ConversionRequest request)
    {
        if (request is null)
            return ConversionResult.Fail("Conversion request cannot be null.");

        if (request.InputBytes.IsEmpty)
            return ConversionResult.Fail("Input file is empty.");

        if (!IsSupportedDirection(request.InputFormat, request.OutputFormat, out string? directionError))
            return ConversionResult.Fail(directionError!);

        ReadOnlyMemory<byte>? binBytes = request.BinBytes;
        string inputSha = ComputeSha256Hex(request.InputBytes.Span);
        string? binSha = binBytes.HasValue ? ComputeSha256Hex(binBytes.Value.Span) : null;

        MapPack pack;
        A2lLayoutInfo? a2lLayout = null;
        int rawShownCount = 0;

        switch (request.InputFormat)
        {
            case MapFormat.A2l:
                if (!binBytes.HasValue)
                {
                    return ConversionResult.Fail(
                        "A BIN file is required when converting from A2L.",
                        needsBin: true);
                }

                A2lReadResult a2lResult = A2lReader.Read(
                    request.InputBytes.Span,
                    binBytes.Value.Span,
                    request.A2lOptions ?? new A2lOptions());
                if (!a2lResult.IsSuccess || a2lResult.Pack is null)
                    return ConversionResult.Fail(a2lResult.Error ?? "Failed to read A2L input.");

                pack = a2lResult.Pack;
                a2lLayout = a2lResult.Layout;
                rawShownCount = a2lResult.RawShownCount;
                break;

            case MapFormat.Kp:
                ReadResult kpRead = binBytes.HasValue
                    ? KpCodec.Read(request.InputBytes.Span, binBytes.Value.Length, binBytes.Value.Span)
                    : KpCodec.Read(request.InputBytes.Span, binLength: null);
                if (!kpRead.IsSuccess || kpRead.Pack is null)
                    return ConversionResult.Fail(kpRead.Error ?? "Failed to read KP input.");

                pack = kpRead.Pack;
                break;

            case MapFormat.Xdf:
                ReadResult xdfRead = XdfCodec.Read(request.InputBytes.Span, binBytes?.Length);
                if (!xdfRead.IsSuccess || xdfRead.Pack is null)
                    return ConversionResult.Fail(xdfRead.Error ?? "Failed to read XDF input.");

                pack = xdfRead.Pack;
                break;

            default:
                return ConversionResult.Fail($"Unsupported input format: {request.InputFormat}.");
        }

        string title = !string.IsNullOrWhiteSpace(request.TitleOverride)
            ? request.TitleOverride.Trim()
            : DeriveTitle(request.InputName);

        switch (request.OutputFormat)
        {
            case OutputFormat.Xdf:
                return WriteXdfResult(
                    pack,
                    request,
                    title,
                    binBytes,
                    inputSha,
                    binSha,
                    rawShownCount,
                    a2lLayout);

            case OutputFormat.Kp292:
                return WriteKp292Result(
                    pack,
                    request,
                    title,
                    binBytes,
                    inputSha,
                    binSha,
                    rawShownCount,
                    a2lLayout);

            default:
                return ConversionResult.Fail($"Unsupported output format: {request.OutputFormat}.");
        }
    }

    /// <summary>
    /// Reads input files, validates against path collisions, converts, and atomically writes the output
    /// (and optional pretty-printed JSON conversion report) via temporary files.
    /// </summary>
    public static FileConversionResult ConvertFile(FileConversionRequest request)
    {
        if (request is null)
            return FileConversionResult.Fail("Conversion request cannot be null.");

        if (string.IsNullOrWhiteSpace(request.InputPath))
            return FileConversionResult.Fail("Select an input map pack file.");

        if (string.IsNullOrWhiteSpace(request.OutputPath))
            return FileConversionResult.Fail("Specify an output file path.");

        string inputPath = request.InputPath.Trim();
        string? binPath = string.IsNullOrWhiteSpace(request.BinPath) ? null : request.BinPath.Trim();
        string outputPath = request.OutputPath.Trim();
        string? reportPath = string.IsNullOrWhiteSpace(request.ReportPath) ? null : request.ReportPath.Trim();

        var inputs = new List<string>(2) { inputPath };
        if (binPath is not null)
            inputs.Add(binPath);

        var outputs = new List<(string Label, string Path)>(2) { ("Output", outputPath) };
        if (reportPath is not null)
            outputs.Add(("Report", reportPath));

        if (!AtomicFileIo.TryCheckOutputCollisions(outputs, inputs, out string? collisionError))
            return FileConversionResult.Fail(collisionError);

        byte[] inputBytes;
        byte[]? binBytes = null;
        try
        {
            if (!File.Exists(inputPath))
                return FileConversionResult.Fail($"Input file not found: {inputPath}");

            inputBytes = File.ReadAllBytes(inputPath);

            if (binPath is not null)
            {
                if (!File.Exists(binPath))
                    return FileConversionResult.Fail($"BIN file not found: {binPath}");

                binBytes = File.ReadAllBytes(binPath);
            }
        }
        catch (Exception ex) when (AtomicFileIo.IsFileSystemException(ex))
        {
            return FileConversionResult.Fail($"Could not read input file: {ex.Message}");
        }

        MapFormat? detectedFormat = request.InputFormatOverride ?? DetectFormat(inputPath, inputBytes);
        if (detectedFormat is null)
        {
            return FileConversionResult.Fail(
                "Could not recognize the input map pack format. Supported inputs are A2L (.a2l), WinOLS KP (.kp), and TunerPro XDF (.xdf).");
        }

        ConversionResult converted = Convert(new ConversionRequest
        {
            InputFormat = detectedFormat.Value,
            InputBytes = inputBytes,
            InputName = Path.GetFileName(inputPath),
            BinBytes = binBytes is not null ? new ReadOnlyMemory<byte>(binBytes) : (ReadOnlyMemory<byte>?)null,
            OutputFormat = request.OutputFormat,
            KpNaming = request.KpNaming,
            A2lOptions = request.A2lOptions ?? new A2lOptions(),
            TitleOverride = request.TitleOverride,
        });

        if (!converted.IsSuccess || converted.Summary is null)
        {
            return FileConversionResult.Fail(
                converted.Error ?? "Conversion failed.",
                needsBin: converted.NeedsBin,
                skipped: converted.Skipped,
                notes: converted.Notes);
        }

        string writeTarget = "output";
        try
        {
            using AtomicFileIo.StagedWrite stagedOutput = AtomicFileIo.StageWrite(outputPath, converted.OutputBytes);
            AtomicFileIo.StagedWrite? stagedReport = null;
            try
            {
                if (reportPath is not null)
                {
                    writeTarget = "report";
                    byte[] reportBytes = ConversionReport.SerializeJson(
                        inputPath,
                        binPath,
                        outputPath,
                        converted.Summary,
                        converted.Skipped,
                        converted.Notes);
                    stagedReport = AtomicFileIo.StageWrite(reportPath, reportBytes);
                }

                writeTarget = "output";
                stagedOutput.Commit();

                if (stagedReport is not null)
                {
                    writeTarget = "report";
                    stagedReport.Commit();
                }
            }
            finally
            {
                stagedReport?.Dispose();
            }
        }
        catch (Exception ex) when (AtomicFileIo.IsFileSystemException(ex))
        {
            return FileConversionResult.Fail(
                $"Could not write {writeTarget} file: {ex.Message}",
                skipped: converted.Skipped,
                notes: converted.Notes);
        }

        return FileConversionResult.Ok(
            Path.GetFullPath(outputPath),
            reportPath is not null ? Path.GetFullPath(reportPath) : null,
            converted.Summary,
            converted.Skipped,
            converted.Notes);
    }

    private static ConversionResult WriteXdfResult(
        MapPack pack,
        ConversionRequest request,
        string title,
        ReadOnlyMemory<byte>? binBytes,
        string inputSha,
        string? binSha,
        int rawShownCount,
        A2lLayoutInfo? a2lLayout)
    {
        uint? binSize = pack.BinSize ?? (binBytes.HasValue ? (uint)binBytes.Value.Length : null);
        string description = BuildXdfDescription(pack, request.InputName);

        WriteResult writeRes = XdfWriter.Write(pack, new XdfWriteOptions
        {
            Title = title,
            Description = description,
            BinSize = binSize,
            VerifyBin = binBytes,
        }, out XdfWriteCounts axisCounts);

        HashSet<int> writeSkippedIndices = [.. writeRes.Skipped.Select(s => s.Index)];
        IReadOnlyList<SkippedItem> combinedSkipped = CombineLists(pack.Skipped, writeRes.Skipped);
        IReadOnlyList<string> mapNotes = AggregateMapNotes(pack.Maps, writeSkippedIndices);
        IReadOnlyList<string> combinedNotes = CombineNotes(pack.Notes, mapNotes, writeRes.Notes);

        if (!writeRes.IsSuccess || writeRes.Bytes is null)
        {
            return ConversionResult.Fail(
                writeRes.Error ?? "Failed to write XDF output.",
                skipped: combinedSkipped,
                notes: combinedNotes);
        }

        int totalSeen = pack.TotalItemsSeen > 0
            ? pack.TotalItemsSeen
            : pack.Maps.Count + pack.Skipped.Count;

        var summary = new ConversionSummary
        {
            SourceFormat = request.InputFormat,
            TargetFormat = OutputFormat.Xdf,
            InputSha256 = inputSha,
            BinSha256 = binSha,
            OutputSha256 = ComputeSha256Hex(writeRes.Bytes),
            TotalItemsSeen = totalSeen,
            MapsWritten = axisCounts.MapsWritten,
            SkippedCount = combinedSkipped.Count,
            RawShownCount = rawShownCount,
            EepromAxes = axisCounts.EepromAxes,
            FreeEditableAxes = axisCounts.LabelAxes,
            IndexAxes = axisCounts.IndexAxes,
            ReplacedChars = 0,
            A2lLayout = a2lLayout,
        };

        return ConversionResult.Ok(writeRes.Bytes, summary, combinedSkipped, combinedNotes);
    }

    private static ConversionResult WriteKp292Result(
        MapPack pack,
        ConversionRequest request,
        string title,
        ReadOnlyMemory<byte>? binBytes,
        string inputSha,
        string? binSha,
        int rawShownCount,
        A2lLayoutInfo? a2lLayout)
    {
        uint? effectiveBinSize = pack.BinSize is > 0
            ? pack.BinSize
            : (binBytes.HasValue ? (uint)binBytes.Value.Length : null);

        if (effectiveBinSize is null or 0)
        {
            string missingBinError = binBytes is { IsEmpty: true }
                ? "The selected BIN file is empty (0 bytes). Select a non-empty BIN file matching this XDF."
                : "This XDF does not declare a BIN size (<REGION size>). Select the matching BIN file so the WinOLS KP header size can be set.";
            return ConversionResult.Fail(
                missingBinError,
                needsBin: true,
                skipped: pack.Skipped,
                notes: CombineNotes(pack.Notes, AggregateMapNotes(pack.Maps, skippedIndices: null), []));
        }

        KpWriteResult kpRes = KpCodec.Write292(pack, new KpWriteOptions(
            Title: title,
            BinSize: effectiveBinSize.Value,
            Naming: request.KpNaming,
            VerifyBin: binBytes));

        HashSet<int> writeSkippedIndices = [.. kpRes.Skipped.Select(s => s.Index)];
        IReadOnlyList<SkippedItem> combinedSkipped = CombineLists(pack.Skipped, kpRes.Skipped);
        IReadOnlyList<string> mapNotes = AggregateMapNotes(pack.Maps, writeSkippedIndices);
        IReadOnlyList<string> combinedNotes = CombineNotes(pack.Notes, mapNotes, kpRes.Notes);

        if (!kpRes.IsSuccess)
        {
            return ConversionResult.Fail(
                kpRes.Error ?? "Failed to write KP output.",
                skipped: combinedSkipped,
                notes: combinedNotes);
        }

        int eepromAxes = 0;
        int indexAxes = kpRes.OrdinalFallbackAxes;

        foreach (MapEntry map in pack.Maps)
        {
            if (writeSkippedIndices.Contains(map.Index))
                continue;

            CountKpAxes(map, ref eepromAxes, ref indexAxes);
        }

        int totalSeen = pack.TotalItemsSeen > 0
            ? pack.TotalItemsSeen
            : pack.Maps.Count + pack.Skipped.Count;

        var summary = new ConversionSummary
        {
            SourceFormat = request.InputFormat,
            TargetFormat = OutputFormat.Kp292,
            InputSha256 = inputSha,
            BinSha256 = binSha,
            OutputSha256 = ComputeSha256Hex(kpRes.Bytes),
            TotalItemsSeen = totalSeen,
            MapsWritten = kpRes.MapsWritten,
            SkippedCount = combinedSkipped.Count,
            RawShownCount = rawShownCount,
            EepromAxes = eepromAxes,
            FreeEditableAxes = kpRes.FreeEditableAxes,
            IndexAxes = indexAxes,
            ReplacedChars = kpRes.ReplacedNonCp1252Chars,
            A2lLayout = a2lLayout,
        };

        return ConversionResult.Ok(kpRes.Bytes, summary, combinedSkipped, combinedNotes);
    }

    private static void CountKpAxes(MapEntry map, ref int eepromAxes, ref int indexAxes)
    {
        if (map.Shape == Shape.Scalar)
            return;

        ClassifyKpAxis(map.X, ref eepromAxes, ref indexAxes);
        if (map.Shape == Shape.Map)
            ClassifyKpAxis(map.Y, ref eepromAxes, ref indexAxes);
    }

    private static void ClassifyKpAxis(Axis? axis, ref int eepromAxes, ref int indexAxes)
    {
        switch (axis)
        {
            case DataAxis:
                eepromAxes++;
                break;
            case LabelAxis:
                // Counted by Kp292Writer as FreeEditableAxes or OrdinalFallbackAxes.
                break;
            default:
                indexAxes++;
                break;
        }
    }

    private static bool IsSupportedDirection(MapFormat input, OutputFormat output, out string? error)
    {
        switch ((input, output))
        {
            case (MapFormat.A2l, OutputFormat.Xdf):
            case (MapFormat.A2l, OutputFormat.Kp292):
            case (MapFormat.Kp, OutputFormat.Xdf):
            case (MapFormat.Xdf, OutputFormat.Kp292):
                error = null;
                return true;

            case (MapFormat.Xdf, OutputFormat.Xdf):
                error = "Input is already a TunerPro XDF file; choose WinOLS KP (.kp) as the output format.";
                return false;

            case (MapFormat.Kp, OutputFormat.Kp292):
                error = "Input is already a WinOLS KP file; choose TunerPro XDF (.xdf) as the output format.";
                return false;

            default:
                error = $"Conversion from {input} to {output} is not supported.";
                return false;
        }
    }

    private static string DeriveTitle(string inputName)
    {
        if (!string.IsNullOrWhiteSpace(inputName))
        {
            string stem = Path.GetFileNameWithoutExtension(inputName).Trim();
            if (!string.IsNullOrEmpty(stem))
                return stem;
        }

        return "MapPack";
    }

    private static string BuildXdfDescription(MapPack pack, string inputName)
    {
        string source = !string.IsNullOrWhiteSpace(pack.FormatDetail)
            ? pack.FormatDetail
            : pack.SourceFormat.ToString();
        return string.IsNullOrWhiteSpace(inputName)
            ? $"Converted from {source}"
            : $"Converted from {source} ({inputName})";
    }

    private static List<string> AggregateMapNotes(
        IReadOnlyList<MapEntry> maps,
        HashSet<int>? skippedIndices)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var order = new List<string>();
        HashSet<string>? seenInMap = null;

        foreach (MapEntry map in maps)
        {
            if (map.Notes.Count == 0)
                continue;
            if (skippedIndices is not null && skippedIndices.Contains(map.Index))
                continue;

            seenInMap?.Clear();
            foreach (ConversionNote note in map.Notes)
            {
                if (string.IsNullOrWhiteSpace(note.Message))
                    continue;

                if (map.Notes.Count > 1)
                {
                    seenInMap ??= new HashSet<string>(StringComparer.Ordinal);
                    if (!seenInMap.Add(note.Message))
                        continue;
                }

                if (counts.TryGetValue(note.Message, out int count))
                {
                    counts[note.Message] = count + 1;
                }
                else
                {
                    counts[note.Message] = 1;
                    order.Add(note.Message);
                }
            }
        }

        if (order.Count == 0)
            return [];

        var aggregated = new List<string>(order.Count);
        foreach (string message in order)
            aggregated.Add($"{counts[message]} map(s): {message}");
        return aggregated;
    }

    private static IReadOnlyList<string> CombineNotes(
        IReadOnlyList<string> first,
        IReadOnlyList<string> second,
        IReadOnlyList<string> third)
    {
        int total = first.Count + second.Count + third.Count;
        if (total == 0) return [];
        if (second.Count == 0 && third.Count == 0) return first;
        if (first.Count == 0 && third.Count == 0) return second;
        if (first.Count == 0 && second.Count == 0) return third;

        var list = new List<string>(total);
        list.AddRange(first);
        list.AddRange(second);
        list.AddRange(third);
        return list;
    }

    private static IReadOnlyList<T> CombineLists<T>(IReadOnlyList<T> first, IReadOnlyList<T> second)
    {
        if (first.Count == 0) return second;
        if (second.Count == 0) return first;
        var list = new List<T>(first.Count + second.Count);
        list.AddRange(first);
        list.AddRange(second);
        return list;
    }

    private static string ComputeSha256Hex(ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(data, hash);
        return System.Convert.ToHexStringLower(hash);
    }

    private static ReadOnlySpan<byte> TrimUtf8BomAndWhitespace(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            bytes = bytes[3..];

        int i = 0;
        while (i < bytes.Length && bytes[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;

        return bytes[i..];
    }
}
