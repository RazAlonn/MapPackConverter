using System.IO;
using System.Text;
using MapPackConverter.App;
using MapPackCore;

namespace MapPackConverter.App.Tests;

public sealed class ConversionUiRulesTests : IDisposable
{
    private readonly string _tempDir;

    public ConversionUiRulesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MapPackConverter_UiRules_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore transient cleanup failures.
        }
    }

    [Fact]
    public void TrySuggestOutputPath_ResolvesRelativePathsAndCollision()
    {
        if (OperatingSystem.IsWindows())
        {
            string expectedDir = Path.GetDirectoryName(Path.GetFullPath("C:tune.a2l"))!;
            Assert.Equal(
                Path.Combine(expectedDir, "tune.xdf"),
                ConversionUiRules.TrySuggestOutputPath("C:tune.a2l", OutputFormat.Xdf));

            string expectedXdfDir = Path.GetDirectoryName(Path.GetFullPath("C:tune.xdf"))!;
            Assert.Equal(
                Path.Combine(expectedXdfDir, "tune_converted.xdf"),
                ConversionUiRules.TrySuggestOutputPath("C:tune.xdf", OutputFormat.Xdf));

            // Also check the current working drive so the directory is guaranteed not to be a drive root.
            char currentDrive = Environment.CurrentDirectory[0];
            string currentDriveRelative = $"{currentDrive}:tune.a2l";
            Assert.Equal(
                Path.Combine(Environment.CurrentDirectory, "tune.xdf"),
                ConversionUiRules.TrySuggestOutputPath(currentDriveRelative, OutputFormat.Xdf));
        }

        Assert.Equal(
            Path.Combine(Environment.CurrentDirectory, "tune.xdf"),
            ConversionUiRules.TrySuggestOutputPath("tune.a2l", OutputFormat.Xdf));
        Assert.Equal(
            Path.Combine(Environment.CurrentDirectory, "tune_converted.xdf"),
            ConversionUiRules.TrySuggestOutputPath("tune.xdf", OutputFormat.Xdf));
    }

    [Theory]
    [InlineData(".a2l", OutputFormat.Xdf, "MapPack.xdf")]
    [InlineData(".a2l", OutputFormat.Kp292, "MapPack.kp")]
    [InlineData(".kp", OutputFormat.Xdf, "MapPack.xdf")]
    [InlineData(".xdf", OutputFormat.Kp292, "MapPack.kp")]
    public void TrySuggestOutputPath_DotfileFallsBackToMapPackStem(string fileName, OutputFormat target, string expectedName)
    {
        string input = Path.Combine(_tempDir, fileName);
        Assert.Equal(
            Path.Combine(_tempDir, expectedName),
            ConversionUiRules.TrySuggestOutputPath(input, target));
    }

    [Fact]
    public void TrySuggestOutputPath_ReturnsNullForEmptyOrRootPath()
    {
        Assert.Null(ConversionUiRules.TrySuggestOutputPath("   ", OutputFormat.Xdf));
        Assert.Null(ConversionUiRules.TrySuggestOutputPath(Path.GetPathRoot(_tempDir)!, OutputFormat.Xdf));
    }

    [Fact]
    public void TrySwapOutputExtension_AvoidsInputCollision()
    {
        string inputKp = Path.Combine(_tempDir, "tune.kp");
        string currentXdf = Path.Combine(_tempDir, "tune.xdf");

        Assert.Equal(
            Path.Combine(_tempDir, "tune_converted.kp"),
            ConversionUiRules.TrySwapOutputExtension(currentXdf, OutputFormat.Kp292, inputKp));

        // Case-insensitive collision detection.
        Assert.Equal(
            Path.Combine(_tempDir, "tune_converted.kp"),
            ConversionUiRules.TrySwapOutputExtension(currentXdf, OutputFormat.Kp292, Path.Combine(_tempDir, "TUNE.KP")));

        // No collision when input has a different extension.
        string inputA2l = Path.Combine(_tempDir, "tune.a2l");
        Assert.Equal(
            Path.Combine(_tempDir, "tune.kp"),
            ConversionUiRules.TrySwapOutputExtension(currentXdf, OutputFormat.Kp292, inputA2l));

        // Unrecognized output extension is left untouched.
        Assert.Null(ConversionUiRules.TrySwapOutputExtension(Path.Combine(_tempDir, "custom.out"), OutputFormat.Kp292, inputA2l));
    }

    [Fact]
    public void ClassifyDroppedPaths_PrefersExplicitMapExtensionsOverSniffedXmlOrC()
    {
        string notesXml = Path.Combine(_tempDir, "notes.xml");
        string headerC = Path.Combine(_tempDir, "header.c");
        string packA2l = Path.Combine(_tempDir, "pack.a2l");
        string packKp = Path.Combine(_tempDir, "pack.kp");
        string ecuBin = Path.Combine(_tempDir, "ecu.bin");

        File.WriteAllText(notesXml, "<?xml version=\"1.0\"?><root />");
        File.WriteAllText(headerC, "// C source comment\nint x = 0;");
        File.WriteAllText(packA2l, "ASAP2_VERSION 1 61");
        File.WriteAllBytes(packKp, [0x0B, 0x00, 0x00, 0x00, .. "WinOLS File\0"u8]);
        File.WriteAllBytes(ecuBin, [0x00, 0x01, 0x02, 0x03]);

        var (map1, bin1) = ConversionUiRules.ClassifyDroppedPaths([notesXml, packA2l, ecuBin]);
        Assert.Equal(packA2l, map1);
        Assert.Equal(ecuBin, bin1);

        var (map2, bin2) = ConversionUiRules.ClassifyDroppedPaths([headerC, packKp]);
        Assert.Equal(packKp, map2);
        Assert.Null(bin2);

        // Sniffed files still work when no explicit map pack extension is present.
        var (map3, bin3) = ConversionUiRules.ClassifyDroppedPaths([notesXml, ecuBin]);
        Assert.Equal(notesXml, map3);
        Assert.Equal(ecuBin, bin3);
    }

    [Fact]
    public void TryResolveInitialDirectory_NormalizesRelativeDotPaths()
    {
        string? dotDir = ConversionUiRules.TryResolveInitialDirectory(Path.Combine(".", "tune.a2l"));
        Assert.Equal(Path.GetFullPath("."), dotDir);
        Assert.True(Path.IsPathFullyQualified(dotDir!));

        string? parentDir = ConversionUiRules.TryResolveInitialDirectory(Path.Combine("..", "tune.a2l"));
        Assert.Equal(Path.GetFullPath(".."), parentDir);
        Assert.True(Path.IsPathFullyQualified(parentDir!));

        // Relative ./sub path normalized against an existing subdirectory.
        string subDir = Path.Combine(_tempDir, "sub");
        Directory.CreateDirectory(subDir);
        string? normalizedSub = ConversionUiRules.TryResolveInitialDirectory(Path.Combine(_tempDir, ".", "sub", "tune.a2l"));
        Assert.Equal(subDir, normalizedSub);

        string cwdName = Path.GetFileName(Environment.CurrentDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (!string.IsNullOrEmpty(cwdName))
        {
            string? parentRoundTrip = ConversionUiRules.TryResolveInitialDirectory(Path.Combine("..", cwdName, "tune.a2l"));
            Assert.Equal(Path.GetFullPath(Environment.CurrentDirectory), parentRoundTrip);
        }

        Assert.Null(ConversionUiRules.TryResolveInitialDirectory(Path.Combine(".", "nonexistent_sub_dir_xyz", "tune.a2l")));
        Assert.Null(ConversionUiRules.TryResolveInitialDirectory("tune.a2l"));
        Assert.Null(ConversionUiRules.TryResolveInitialDirectory("   "));
        Assert.Null(ConversionUiRules.TryResolveInitialDirectory(Path.Combine("\0", "tune.a2l")));
    }

    [Theory]
    [InlineData(" 0x80000000 ", true, 0x80000000u)]
    [InlineData("0X1A2b", true, 0x1A2Bu)]
    [InlineData("deadbeef", true, 0xDEADBEEFu)]
    [InlineData("0x 80000000", false, 0u)]
    [InlineData("0x", false, 0u)]
    [InlineData("", false, 0u)]
    [InlineData("0x100000000", false, 0u)]
    public void TryParseHexUInt_TrimsOuterWhitespaceAndRejectsInteriorSpace(string input, bool expectedSuccess, uint expectedValue)
    {
        bool parsed = ConversionUiRules.TryParseHexUInt(input, out uint actual);
        Assert.Equal(expectedSuccess, parsed);
        if (expectedSuccess)
            Assert.Equal(expectedValue, actual);
    }

    [Fact]
    public void DetectFileFormat_HandlesLeadingWhitespacePast4KbAndChunkBoundaries()
    {
        string paddedA2l = Path.Combine(_tempDir, "padded_a2l.dat");
        File.WriteAllText(paddedA2l, new string(' ', 6000) + "\r\nASAP2_VERSION 1 61\n", Encoding.ASCII);
        Assert.Equal(MapFormat.A2l, ConversionUiRules.DetectFileFormat(paddedA2l));

        // UTF-8 BOM followed by >4 KB of whitespace before XDF header.
        string bomPaddedXdf = Path.Combine(_tempDir, "bom_padded_xdf.dat");
        byte[] bomXdfBytes =
        [
            0xEF, 0xBB, 0xBF,
            .. Encoding.ASCII.GetBytes(new string(' ', 5000) + "<XDFFORMAT version=\"1.80\">"),
        ];
        File.WriteAllBytes(bomPaddedXdf, bomXdfBytes);
        Assert.Equal(MapFormat.Xdf, ConversionUiRules.DetectFileFormat(bomPaddedXdf));

        // Magic token straddling the 4096-byte chunk boundary.
        string boundaryA2l = Path.Combine(_tempDir, "boundary_a2l.dat");
        File.WriteAllText(boundaryA2l, new string(' ', 4090) + "ASAP2_VERSION 1 61", Encoding.ASCII);
        Assert.Equal(MapFormat.A2l, ConversionUiRules.DetectFileFormat(boundaryA2l));
    }

    [Fact]
    public void FormatByteSize_Avoids1024RoundingArtifactsAndFormatsGigabytes()
    {
        Assert.Equal("0 B", ConversionUiRules.FormatByteSize(0));
        Assert.Equal("512 B", ConversionUiRules.FormatByteSize(512));
        Assert.Equal("1 KB", ConversionUiRules.FormatByteSize(1024));

        string justBelowPromotion = ConversionUiRules.FormatByteSize(1_048_524);
        Assert.EndsWith(" KB", justBelowPromotion);
        Assert.DoesNotContain("1024", justBelowPromotion);

        Assert.Equal("1 MB", ConversionUiRules.FormatByteSize(1_048_525));
        Assert.Equal("1 MB", ConversionUiRules.FormatByteSize(1_048_550));
        Assert.Equal("1 MB", ConversionUiRules.FormatByteSize(1_048_575));
        Assert.Equal("1 MB", ConversionUiRules.FormatByteSize(1_048_576));

        // Just below 1 GiB where MB formatting would otherwise round to "1024 MB".
        Assert.Equal("1 GB", ConversionUiRules.FormatByteSize(1_073_740_000));
        Assert.Equal("1 GB", ConversionUiRules.FormatByteSize(1024L * 1024 * 1024));
        Assert.Equal("2 GB", ConversionUiRules.FormatByteSize(2L * 1024 * 1024 * 1024));
    }

    [Fact]
    public void ClampTopToWorkArea_HandlesStackedMonitorsAndShortMonitor()
    {
        // Monitor stacked above primary (negative Y coordinates).
        Assert.Equal(-600, ConversionUiRules.ClampTopToWorkArea(-600, 400, -1080, -40));
        Assert.Equal(-440, ConversionUiRules.ClampTopToWorkArea(-300, 400, -1080, -40));
        Assert.Equal(-1080, ConversionUiRules.ClampTopToWorkArea(-1200, 400, -1080, -40));

        // Monitor stacked below primary.
        Assert.Equal(1200, ConversionUiRules.ClampTopToWorkArea(1200, 400, 1080, 2120));
        Assert.Equal(1720, ConversionUiRules.ClampTopToWorkArea(1900, 400, 1080, 2120));
        Assert.Equal(1080, ConversionUiRules.ClampTopToWorkArea(900, 400, 1080, 2120));

        // Short monitor where window is taller than work area: pin title bar to workTop.
        Assert.Equal(0, ConversionUiRules.ClampTopToWorkArea(100, 750, 0, 600));
        Assert.Equal(0, ConversionUiRules.ClampTopToWorkArea(-50, 750, 0, 600));
    }

    [Fact]
    public void ComputeDetailsWindowHeight_BalancesChromeBaselineAndWorkAreaCap()
    {
        Assert.Equal(660, ConversionUiRules.ComputeDetailsWindowHeight(400, 350, 1000));
        Assert.Equal(700, ConversionUiRules.ComputeDetailsWindowHeight(450, 450, 1000));
        Assert.Equal(820, ConversionUiRules.ComputeDetailsWindowHeight(820, 400, 1000));
        Assert.Equal(600, ConversionUiRules.ComputeDetailsWindowHeight(400, 450, 600));
    }
}
