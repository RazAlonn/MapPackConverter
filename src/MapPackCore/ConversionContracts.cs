namespace MapPackCore;

/// <summary>Supported conversion output formats.</summary>
public enum OutputFormat
{
    /// <summary>TunerPro XDF 1.80 XML.</summary>
    Xdf,

    /// <summary>WinOLS map pack (.kp) format 292 (compatible with WinOLS 2.24, 4.x, and 5.x).</summary>
    Kp292,
}

/// <summary>In-memory conversion request.</summary>
public sealed record ConversionRequest
{
    public MapFormat InputFormat { get; init; }
    public ReadOnlyMemory<byte> InputBytes { get; init; }
    public string InputName { get; init; } = string.Empty;
    public ReadOnlyMemory<byte>? BinBytes { get; init; }
    public OutputFormat OutputFormat { get; init; }
    public KpNaming KpNaming { get; init; } = KpNaming.AsIs;
    public A2lOptions A2lOptions { get; init; } = new();
    public string? TitleOverride { get; init; }
}

/// <summary>Structured summary of a completed conversion.</summary>
public sealed record ConversionSummary
{
    public MapFormat SourceFormat { get; init; }
    public OutputFormat TargetFormat { get; init; }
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
    public A2lLayoutInfo? A2lLayout { get; init; }
}

/// <summary>Result of an in-memory map-pack conversion.</summary>
public sealed record ConversionResult
{
    public bool IsSuccess => Error is null && Summary is not null;
    public string? Error { get; init; }
    public bool NeedsBin { get; init; }
    public byte[] OutputBytes { get; init; } = [];
    public ConversionSummary? Summary { get; init; }
    public IReadOnlyList<SkippedItem> Skipped { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];

    internal static ConversionResult Ok(
        byte[] outputBytes,
        ConversionSummary summary,
        IReadOnlyList<SkippedItem> skipped,
        IReadOnlyList<string> notes) =>
        new()
        {
            OutputBytes = outputBytes,
            Summary = summary,
            Skipped = skipped,
            Notes = notes,
        };

    internal static ConversionResult Fail(
        string error,
        bool needsBin = false,
        IReadOnlyList<SkippedItem>? skipped = null,
        IReadOnlyList<string>? notes = null) =>
        new()
        {
            Error = error,
            NeedsBin = needsBin,
            Skipped = skipped ?? [],
            Notes = notes ?? [],
        };
}

/// <summary>File-based conversion request with atomic output and optional JSON report.</summary>
public sealed record FileConversionRequest
{
    public required string InputPath { get; init; }
    public string? BinPath { get; init; }
    public required string OutputPath { get; init; }
    public OutputFormat OutputFormat { get; init; }
    public MapFormat? InputFormatOverride { get; init; }
    public KpNaming KpNaming { get; init; } = KpNaming.AsIs;
    public A2lOptions A2lOptions { get; init; } = new();
    public string? TitleOverride { get; init; }
    public string? ReportPath { get; init; }
}

/// <summary>Result of a file-based map-pack conversion.</summary>
public sealed record FileConversionResult
{
    public bool IsSuccess => Error is null && Summary is not null;
    public string? Error { get; init; }
    public bool NeedsBin { get; init; }
    public string? OutputPath { get; init; }
    public string? ReportPath { get; init; }
    public ConversionSummary? Summary { get; init; }
    public IReadOnlyList<SkippedItem> Skipped { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];

    internal static FileConversionResult Ok(
        string outputPath,
        string? reportPath,
        ConversionSummary summary,
        IReadOnlyList<SkippedItem> skipped,
        IReadOnlyList<string> notes) =>
        new()
        {
            OutputPath = outputPath,
            ReportPath = reportPath,
            Summary = summary,
            Skipped = skipped,
            Notes = notes,
        };

    internal static FileConversionResult Fail(
        string error,
        bool needsBin = false,
        IReadOnlyList<SkippedItem>? skipped = null,
        IReadOnlyList<string>? notes = null) =>
        new()
        {
            Error = error,
            NeedsBin = needsBin,
            Skipped = skipped ?? [],
            Notes = notes ?? [],
        };
}
