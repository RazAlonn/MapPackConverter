using System.Globalization;
using System.IO;
using MapPackCore;

namespace MapPackConverter.App;

internal sealed record SkippedRow(int Number, string Name, string Reason);

/// <summary>Pure path, format-detection, filtering, and summary-formatting rules for the desktop UI.</summary>
internal static class ConversionUiRules
{
    public static (string? MapFile, string? BinFile) ClassifyDroppedPaths(IEnumerable<string> paths)
    {
        string? explicitMapFile = null;
        string? sniffedMapFile = null;
        string? binFile = null;

        foreach (string path in paths)
        {
            if (!File.Exists(path))
                continue;

            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".bin" or ".ori")
            {
                binFile ??= path;
                continue;
            }

            if (ext is ".a2l" or ".kp" or ".xdf")
            {
                explicitMapFile ??= path;
                continue;
            }

            if (explicitMapFile is null && sniffedMapFile is null && DetectFileFormat(path) is not null)
                sniffedMapFile = path;
        }

        return (explicitMapFile ?? sniffedMapFile, binFile);
    }

    public static MapFormat? DetectFileFormat(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                const int chunkSize = 4096;
                const int maxScanBytes = 64 * 1024;
                const int minPrefixBytes = 32;

                byte[] buffer = new byte[chunkSize];
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

                int totalRead = 0;
                while (totalRead < maxScanBytes)
                {
                    int toRead = Math.Min(buffer.Length, maxScanBytes - totalRead);
                    int read = fs.ReadAtLeast(buffer.AsSpan(0, toRead), toRead, throwOnEndOfStream: false);
                    if (read == 0)
                        break;

                    int offset = 0;
                    if (totalRead == 0 && read >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF)
                        offset = 3;

                    totalRead += read;

                    while (offset < read && buffer[offset] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                        offset++;

                    if (offset < read)
                    {
                        // Pull a few more bytes if the first token starts near a chunk boundary.
                        if (offset > 0 && read - offset < minPrefixBytes && read == toRead)
                        {
                            int tail = read - offset;
                            Buffer.BlockCopy(buffer, offset, buffer, 0, tail);
                            int extra = fs.ReadAtLeast(
                                buffer.AsSpan(tail, minPrefixBytes - tail),
                                minPrefixBytes - tail,
                                throwOnEndOfStream: false);
                            return Converter.DetectFormat(path, buffer.AsSpan(0, tail + extra));
                        }

                        return Converter.DetectFormat(path, buffer.AsSpan(offset, read - offset));
                    }

                    if (read < toRead)
                        break;
                }
            }
        }
        catch
        {
            // Fall back to extension-only detection if the file cannot be opened yet.
        }

        return Converter.DetectFormat(path, ReadOnlySpan<byte>.Empty);
    }

    public static string? TryResolveInitialDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            string? dir = Path.GetDirectoryName(path.Trim());
            if (string.IsNullOrEmpty(dir))
                return null;

            // File dialogs expect an absolute directory path, not relative dot-paths.
            string fullDir = Path.GetFullPath(dir);
            return Directory.Exists(fullDir) ? fullDir : null;
        }
        catch
        {
            return null;
        }
    }

    public static string? TrySuggestOutputPath(string inputPath, OutputFormat target)
    {
        string trimmed = inputPath.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;

        try
        {
            string fullInput = Path.GetFullPath(trimmed);
            string fileName = Path.GetFileName(fullInput);
            if (string.IsNullOrEmpty(fileName))
                return null;

            string? dir = Path.GetDirectoryName(fullInput);
            string stem = Path.GetFileNameWithoutExtension(fileName).Trim();
            if (string.IsNullOrEmpty(stem))
                stem = "MapPack";

            string ext = target == OutputFormat.Kp292 ? ".kp" : ".xdf";
            string candidate = string.IsNullOrEmpty(dir) ? stem + ext : Path.Combine(dir, stem + ext);

            // Never suggest a path identical to the input file.
            if (string.Equals(Path.GetFullPath(candidate), fullInput, StringComparison.OrdinalIgnoreCase))
            {
                candidate = string.IsNullOrEmpty(dir)
                    ? stem + "_converted" + ext
                    : Path.Combine(dir, stem + "_converted" + ext);
            }

            return candidate;
        }
        catch
        {
            // Ignore malformed partially-typed paths.
            return null;
        }
    }

    public static string? TrySwapOutputExtension(string currentPath, OutputFormat target, string? inputPath = null)
    {
        string current = currentPath.Trim();
        if (string.IsNullOrEmpty(current))
            return null;

        string targetExt = target == OutputFormat.Kp292 ? ".kp" : ".xdf";
        string currentExt = Path.GetExtension(current);
        if (!currentExt.Equals(".kp", StringComparison.OrdinalIgnoreCase) &&
            !currentExt.Equals(".xdf", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string swapped = Path.ChangeExtension(current, targetExt);

        if (!string.IsNullOrWhiteSpace(inputPath))
        {
            try
            {
                if (string.Equals(Path.GetFullPath(swapped), Path.GetFullPath(inputPath.Trim()), StringComparison.OrdinalIgnoreCase))
                {
                    string withoutExt = swapped[..^targetExt.Length];
                    swapped = withoutExt + "_converted" + targetExt;
                }
            }
            catch
            {
                // Ignore invalid paths during comparison and keep the swapped path.
            }
        }

        return swapped;
    }

    public static (string ShortTag, string BadgeLabel) FormatBadge(MapFormat? format) => format switch
    {
        MapFormat.A2l => ("A2L", "ASAM A2L"),
        MapFormat.Kp => ("KP", "WinOLS KP → TunerPro XDF"),
        MapFormat.Xdf => ("XDF", "TunerPro XDF → WinOLS KP"),
        _ => ("?", "Unknown format"),
    };

    public static string FormatReadyStatus(string inputPath, MapFormat? detectedFormat, OutputFormat target)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
            return "Ready";

        string targetLabel = target == OutputFormat.Kp292 ? "WinOLS KP (format 292)" : "TunerPro XDF";
        string sourceLabel = detectedFormat switch
        {
            MapFormat.A2l => "A2L",
            MapFormat.Kp => "WinOLS KP",
            MapFormat.Xdf => "TunerPro XDF",
            _ => "file",
        };
        return $"Ready to convert {sourceLabel} → {targetLabel}";
    }

    public static string MissingBinPromptText(string? error) =>
        error is not null && error.Contains("REGION", StringComparison.OrdinalIgnoreCase)
            ? "This XDF does not specify a BIN size (<REGION size>). Select the matching BIN file above, then click Convert again."
            : "A matching ECU BIN file is required. Select the BIN file above, then click Convert again.";

    public static bool NeedsCumulativeBinPrompt(
        MapFormat? detectedFormat,
        string binPath,
        IReadOnlyList<SkippedItem> skipped) =>
        detectedFormat == MapFormat.Kp &&
        string.IsNullOrWhiteSpace(binPath) &&
        skipped.Any(s => s.Reason.Contains("BIN file", StringComparison.OrdinalIgnoreCase));

    public static string FormatResultMeta(FileConversionResult result)
    {
        ConversionSummary s = result.Summary!;
        var parts = new List<string>
        {
            $"{s.MapsWritten:N0} maps written ({s.TotalItemsSeen:N0} seen)",
            $"Axes: {s.EepromAxes:N0} BIN, {s.FreeEditableAxes:N0} fixed, {s.IndexAxes:N0} index",
        };

        if (s.SkippedCount > 0)
            parts.Add($"{s.SkippedCount:N0} skipped");
        if (result.Notes.Count > 0)
            parts.Add($"{result.Notes.Count:N0} notes");
        if (s.RawShownCount > 0)
            parts.Add($"{s.RawShownCount:N0} raw-shown");
        if (s.ReplacedChars > 0)
            parts.Add($"{s.ReplacedChars:N0} CP-1252 replaced");
        if (!string.IsNullOrEmpty(result.ReportPath))
            parts.Add($"Report: {Path.GetFileName(result.ReportPath)}");

        return string.Join("  •  ", parts);
    }

    public static IReadOnlyList<SkippedRow> BuildSkippedRows(IReadOnlyList<SkippedItem> skipped)
    {
        var rows = new List<SkippedRow>(skipped.Count);
        for (int i = 0; i < skipped.Count; i++)
        {
            SkippedItem item = skipped[i];
            rows.Add(new SkippedRow(i + 1, item.Name, item.Reason));
        }

        return rows;
    }

    public static IReadOnlyList<SkippedRow> FilterSkippedRows(IReadOnlyList<SkippedRow> rows, string query)
    {
        string trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return rows;

        return rows
            .Where(r =>
                r.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                r.Reason.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public static string FormatNotesText(IReadOnlyList<string> notes) =>
        notes.Count == 0
            ? "No notes."
            : string.Join(Environment.NewLine, notes.Select((n, idx) => $"{idx + 1}. {n}"));

    public static bool TryParseHexUInt(string text, out uint value)
    {
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            text = text[2..];

        return uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }

    public static string FormatByteSize(long bytes)
    {
        const double kb = 1024.0;
        const double mb = 1024.0 * 1024.0;
        const double gb = 1024.0 * 1024.0 * 1024.0;

        // Promote to the next unit before rounding can display "1024 KB" or "1024 MB".
        if (Math.Round(bytes / mb, 2, MidpointRounding.AwayFromZero) >= 1024.0)
            return $"{bytes / gb:0.##} GB";
        if (Math.Round(bytes / kb, 1, MidpointRounding.AwayFromZero) >= 1024.0)
            return $"{bytes / mb:0.##} MB";
        if (bytes >= 1024)
            return $"{bytes / kb:0.#} KB";
        return $"{bytes} B";
    }

    public static double ClampTopToWorkArea(double top, double effectiveHeight, double workTop, double workBottom)
    {
        double height = double.IsNaN(effectiveHeight) ? 0 : Math.Max(0, effectiveHeight);
        if (double.IsNaN(top))
            return workTop;

        if (top + height > workBottom)
            top = Math.Max(workTop, workBottom - height);
        if (top < workTop)
            top = workTop;
        return top;
    }

    public static double ComputeDetailsWindowHeight(double actualHeight, double chromeHeight, double maxWorkHeight)
    {
        double desired = Math.Max(chromeHeight + 250, 660);
        double baseline = double.IsNaN(actualHeight) ? 0 : actualHeight;
        return Math.Min(Math.Max(baseline, desired), maxWorkHeight);
    }
}
