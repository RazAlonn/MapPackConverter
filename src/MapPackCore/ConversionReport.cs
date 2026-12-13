using System.Text.Json;
using System.Text.Json.Serialization;

namespace MapPackCore;

/// <summary>Serializes a file-based conversion summary into a pretty-printed JSON report.</summary>
internal static class ConversionReport
{
    private static readonly JsonSerializerOptions ReportJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static byte[] SerializeJson(
        string inputPath,
        string? binPath,
        string outputPath,
        ConversionSummary summary,
        IReadOnlyList<SkippedItem> skipped,
        IReadOnlyList<string> notes)
    {
        var report = new ConversionReportDto
        {
            InputFile = Path.GetFileName(Path.GetFullPath(inputPath)),
            BinFile = binPath is not null ? Path.GetFileName(Path.GetFullPath(binPath)) : null,
            OutputFile = Path.GetFileName(Path.GetFullPath(outputPath)),
            SourceFormat = summary.SourceFormat.ToString(),
            TargetFormat = summary.TargetFormat.ToString(),
            InputSha256 = summary.InputSha256,
            BinSha256 = summary.BinSha256,
            OutputSha256 = summary.OutputSha256,
            TotalItemsSeen = summary.TotalItemsSeen,
            MapsWritten = summary.MapsWritten,
            SkippedCount = summary.SkippedCount,
            RawShownCount = summary.RawShownCount,
            EepromAxes = summary.EepromAxes,
            FreeEditableAxes = summary.FreeEditableAxes,
            IndexAxes = summary.IndexAxes,
            ReplacedChars = summary.ReplacedChars,
            A2lLayout = summary.A2lLayout is { } layout
                ? new A2lLayoutReportDto
                {
                    RomBase = $"0x{layout.RomBase:X}",
                    RomEnd = $"0x{layout.RomEnd:X}",
                    CalibrationSegments = layout.CalibrationSegments
                        .Select(s => new SegmentReportDto($"0x{s.Start:X}", $"0x{s.End:X}"))
                        .ToList(),
                    EpkAddress = layout.EpkAddress is uint ea ? $"0x{ea:X}" : null,
                    Epk = layout.Epk,
                    IsBigEndian = layout.IsBigEndian,
                }
                : null,
            Notes = notes,
            Skipped = skipped,
        };

        return JsonSerializer.SerializeToUtf8Bytes(report, ReportJsonOptions);
    }

    private sealed class ConversionReportDto
    {
        public string InputFile { get; init; } = string.Empty;
        public string? BinFile { get; init; }
        public string OutputFile { get; init; } = string.Empty;
        public string SourceFormat { get; init; } = string.Empty;
        public string TargetFormat { get; init; } = string.Empty;
        public string InputSha256 { get; init; } = string.Empty;
        public string? BinSha256 { get; init; }
        public string OutputSha256 { get; init; } = string.Empty;
        public int TotalItemsSeen { get; init; }
        public int MapsWritten { get; init; }
        public int SkippedCount { get; init; }
        public int RawShownCount { get; init; }
        public int EepromAxes { get; init; }
        public int FreeEditableAxes { get; init; }
        public int IndexAxes { get; init; }
        public int ReplacedChars { get; init; }
        public A2lLayoutReportDto? A2lLayout { get; init; }
        public IReadOnlyList<string> Notes { get; init; } = [];
        public IReadOnlyList<SkippedItem> Skipped { get; init; } = [];
    }

    private sealed class A2lLayoutReportDto
    {
        public string RomBase { get; init; } = string.Empty;
        public string RomEnd { get; init; } = string.Empty;
        public IReadOnlyList<SegmentReportDto> CalibrationSegments { get; init; } = [];
        public string? EpkAddress { get; init; }
        public string Epk { get; init; } = string.Empty;
        public bool IsBigEndian { get; init; }
    }

    private sealed record SegmentReportDto(string Start, string End);
}
