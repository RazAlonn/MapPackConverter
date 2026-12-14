using MapPackConverter.App;
using MapPackCore;

namespace MapPackConverter.App.Tests;

public sealed class ConversionUiStateTests : IDisposable
{
    private readonly string _tempDir;

    public ConversionUiStateTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MapPackConverter_UiState_" + Guid.NewGuid().ToString("N"));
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
    public void SetInputPath_ReplacesOutputOnDotfileAndClearsWhenUnresolvable()
    {
        string firstFile = Path.Combine(_tempDir, "first.a2l");
        string dotFile = Path.Combine(_tempDir, ".a2l");
        File.WriteAllText(firstFile, "ASAP2_VERSION 1 61");
        File.WriteAllText(dotFile, "ASAP2_VERSION 1 61");

        var state = new ConversionUiState();

        state.SetInputPath(firstFile);
        Assert.Equal(Path.Combine(_tempDir, "first.xdf"), state.OutputPath);

        state.SetInputPath(dotFile);
        Assert.Equal(Path.Combine(_tempDir, "MapPack.xdf"), state.OutputPath);

        // A root directory has no filename, so OutputPath must be cleared rather than staying stale.
        state.SetInputPath(Path.GetPathRoot(_tempDir)!);
        Assert.Empty(state.OutputPath);
    }

    [Fact]
    public void ErrorOnlyDetails_ClosesOnOutputEditAndUnsupportedDrop()
    {
        string unsupportedFile = Path.Combine(_tempDir, "notes.txt");
        File.WriteAllText(unsupportedFile, "plain text");

        var state = new ConversionUiState();

        state.ShowError("Conversion failed.", showDetailsToggle: true);
        state.SetDetailsVisible(true);
        Assert.True(state.DetailsVisible);

        state.SetOutputPath(Path.Combine(_tempDir, "edited.xdf"), editedByUser: true);
        Assert.False(state.DetailsVisible);
        Assert.False(state.HasError);

        state.ShowError("Conversion failed.", showDetailsToggle: true);
        state.SetDetailsVisible(true);
        Assert.True(state.DetailsVisible);

        state.LoadPaths([unsupportedFile], showUnsupportedError: true);
        Assert.True(state.HasError);
        Assert.False(state.ShowErrorDetailsButton);
        Assert.False(state.DetailsVisible);
    }

    [Fact]
    public void TryBuildA2lOptions_UsesRelaxedDefaultWhenPanelHidden()
    {
        var state = new ConversionUiState();

        Assert.False(state.ShowA2lOptions);
        Assert.False(state.StrictEpkCheck);

        // Hidden invalid ROM base text must be ignored while A2L options are hidden.
        state.SetRomBaseOverride("not-valid-hex");

        bool ok = state.TryBuildA2lOptions(out A2lOptions options, out string? error);
        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal(A2lBinMatch.Relaxed, options.BinMatch);
        Assert.Null(options.ManualRomBaseOverride);

        state.SetStrictEpkCheck(true);
        Assert.True(state.TryBuildA2lOptions(out A2lOptions strictOptions, out _));
        Assert.Equal(A2lBinMatch.Strict, strictOptions.BinMatch);
    }

    [Fact]
    public void InPlaceA2lToKp_ClearsHiddenBinPathAndUsesSentBinForPrompt()
    {
        string samplePath = Path.Combine(_tempDir, "sample.a2l");
        string binPath = Path.Combine(_tempDir, "ecu.bin");
        File.WriteAllText(samplePath, "ASAP2_VERSION 1 61");
        File.WriteAllBytes(binPath, [0x00, 0x01, 0x02, 0x03]);

        var state = new ConversionUiState();

        state.SetInputPath(samplePath);
        Assert.True(state.ShowBinSection);

        state.SetBinPath(binPath);
        Assert.Equal(binPath, state.BinPath);
        Assert.Equal("4 B", state.BinSizeLabel);

        // Overwrite the same path with WinOLS KP bytes and refresh format detection.
        File.WriteAllBytes(samplePath, [0x0B, 0x00, 0x00, 0x00, .. "WinOLS File\0"u8]);
        state.RefreshDetectedFormatIfChanged(samplePath);

        Assert.False(state.ShowBinSection);
        Assert.Empty(state.BinPath);

        var result = new FileConversionResult
        {
            OutputPath = Path.Combine(_tempDir, "sample.xdf"),
            Summary = new ConversionSummary
            {
                SourceFormat = MapFormat.Kp,
                TargetFormat = OutputFormat.Xdf,
                TotalItemsSeen = 1,
                MapsWritten = 0,
                SkippedCount = 1,
            },
            Skipped = [new SkippedItem(0, "Map1", "Cumulative axis requires BIN file")],
        };

        // A BIN was sent for this conversion, so the missing-BIN prompt must stay hidden.
        state.DisplayResult(result, TimeSpan.FromMilliseconds(50), sentBinPath: binPath);
        Assert.Null(state.BinPromptText);
        Assert.False(state.ShowBinSection);

        // Without a sent BIN, the cumulative-axis prompt reveals the BIN section.
        state.DisplayResult(result, TimeSpan.FromMilliseconds(50), sentBinPath: null);
        Assert.NotNull(state.BinPromptText);
        Assert.True(state.ShowBinSection);
    }

    [Fact]
    public void TargetSwitchAndKpNamingDefault_FollowsInputFormatUnlessUserOverrides()
    {
        string a2lPath = Path.Combine(_tempDir, "ecu.a2l");
        File.WriteAllText(a2lPath, "ASAP2_VERSION 1 61");

        var state = new ConversionUiState();
        state.SetInputPath(a2lPath);
        Assert.True(state.ShowTargetChoice);
        Assert.Equal(OutputFormat.Xdf, state.TargetFormat);

        state.SetTargetFormat(OutputFormat.Kp292);
        Assert.Equal(Path.Combine(_tempDir, "ecu.kp"), state.OutputPath);
        Assert.Equal(KpNaming.DescriptionAsName, state.KpNaming);

        state.SetKpNaming(KpNaming.SwapIfIdPresent, editedByUser: true);
        state.SetTargetFormat(OutputFormat.Xdf);
        state.SetTargetFormat(OutputFormat.Kp292);
        Assert.Equal(KpNaming.SwapIfIdPresent, state.KpNaming);
    }

    [Fact]
    public void ShowErrorWithoutDetailsToggle_ClosesOpenDetailsEvenWhenResultExists()
    {
        string unsupported = Path.Combine(_tempDir, "notes.txt");
        File.WriteAllText(unsupported, "plain text");

        var state = new ConversionUiState();
        state.DisplayResult(new FileConversionResult
        {
            OutputPath = Path.Combine(_tempDir, "out.xdf"),
            Summary = new ConversionSummary
            {
                SourceFormat = MapFormat.A2l,
                TargetFormat = OutputFormat.Xdf,
                TotalItemsSeen = 2,
                MapsWritten = 1,
                SkippedCount = 1,
            },
            Skipped = [new SkippedItem(0, "Skip1", "Unsupported")],
        }, TimeSpan.FromMilliseconds(50));

        state.SetDetailsVisible(true);
        Assert.True(state.HasResult);
        Assert.True(state.DetailsVisible);

        state.LoadPaths([unsupported], showUnsupportedError: true);
        Assert.True(state.HasError);
        Assert.False(state.ShowErrorDetailsButton);
        Assert.False(state.DetailsVisible);
    }

    [Fact]
    public void SetInputPath_PreservesCustomOutputPathWhenInputPathIsUnchanged()
    {
        string a2l = Path.Combine(_tempDir, "ecu.a2l");
        string bin = Path.Combine(_tempDir, "ecu.bin");
        string customOut = Path.Combine(_tempDir, "custom_export.xdf");
        File.WriteAllText(a2l, "ASAP2_VERSION 1 61");
        File.WriteAllBytes(bin, [0x01, 0x02, 0x03, 0x04]);

        var state = new ConversionUiState();
        state.SetInputPath(a2l);
        state.SetOutputPath(customOut, editedByUser: true);

        // Re-dropping the same A2L together with its BIN must not wipe the custom output path.
        state.LoadPaths([a2l, bin], showUnsupportedError: true);
        Assert.Equal(customOut, state.OutputPath);
        Assert.Equal(bin, state.BinPath);

        // Trailing whitespace in the input box represents the same trimmed path.
        state.SetInputPath(a2l + "  ");
        Assert.Equal(customOut, state.OutputPath);
    }

    [Fact]
    public void BinPlaceholder_ReflectsRequiredStateForA2lAndNeedsBinErrors()
    {
        string a2l = Path.Combine(_tempDir, "ecu.a2l");
        string xdf = Path.Combine(_tempDir, "ecu.xdf");
        string kp = Path.Combine(_tempDir, "ecu.kp");
        string bin = Path.Combine(_tempDir, "ecu.bin");
        File.WriteAllText(a2l, "ASAP2_VERSION 1 61");
        File.WriteAllText(xdf, "<XDFFORMAT version=\"1.80\"></XDFFORMAT>");
        File.WriteAllBytes(kp, [0x0B, 0x00, 0x00, 0x00, .. "WinOLS File\0"u8]);
        File.WriteAllBytes(bin, [0x01, 0x02, 0x03, 0x04]);

        var state = new ConversionUiState();

        // A2L always requires a matching BIN.
        state.SetInputPath(a2l);
        Assert.True(state.IsBinRequired);
        Assert.Equal("Required matching ECU .bin file", state.BinPlaceholderText);

        // KP + dropped BIN treats BIN as optional.
        state.LoadPaths([kp, bin], showUnsupportedError: true);
        Assert.False(state.IsBinRequired);
        Assert.Equal("Optional matching ECU .bin file", state.BinPlaceholderText);

        // XDF without REGION size flips BIN to required once NeedsBin is returned.
        state.SetInputPath(xdf);
        Assert.False(state.IsBinRequired);
        state.DisplayResult(new FileConversionResult
        {
            Error = "XDF has no REGION size",
            NeedsBin = true,
        }, TimeSpan.FromMilliseconds(10));
        Assert.True(state.IsBinRequired);
        Assert.Equal("Required matching ECU .bin file", state.BinPlaceholderText);

        state.ClearInput();
        Assert.False(state.IsBinRequired);
        Assert.Equal("Optional matching ECU .bin file", state.BinPlaceholderText);
    }

    [Fact]
    public void SetInputPath_SameFileReloadClosesErrorOnlyDetails()
    {
        string xdf = Path.Combine(_tempDir, "ecu.xdf");
        File.WriteAllText(xdf, "<XDFFORMAT version=\"1.80\"></XDFFORMAT>");

        var state = new ConversionUiState();
        state.SetInputPath(xdf);
        state.DisplayResult(new FileConversionResult
        {
            Error = "Conversion failed.",
            NeedsBin = true,
            Notes = ["Note 1"],
        }, TimeSpan.FromMilliseconds(10));

        Assert.True(state.HasError);
        Assert.True(state.ShowErrorDetailsButton);
        state.SetDetailsVisible(true);
        Assert.True(state.DetailsVisible);

        // Reloading the same path clears the error and must also close error-only details.
        state.SetInputPath(xdf);
        Assert.False(state.HasError);
        Assert.False(state.ShowErrorDetailsButton);
        Assert.False(state.DetailsVisible);
    }

    [Fact]
    public void DisplayResult_NonNeedsBinFailureClearsStaleBinPromptAndRequiredState()
    {
        string xdf = Path.Combine(_tempDir, "ecu.xdf");
        File.WriteAllText(xdf, "<XDFFORMAT version=\"1.80\"></XDFFORMAT>");

        var state = new ConversionUiState();
        state.SetInputPath(xdf);
        state.DisplayResult(new FileConversionResult
        {
            Error = "XDF has no REGION size",
            NeedsBin = true,
        }, TimeSpan.FromMilliseconds(10));

        Assert.True(state.IsBinRequired);
        Assert.NotNull(state.BinPromptText);

        state.DisplayResult(new FileConversionResult
        {
            Error = "Output file is an input file.",
            NeedsBin = false,
        }, TimeSpan.FromMilliseconds(10));

        Assert.False(state.IsBinRequired);
        Assert.Null(state.BinPromptText);
    }

    [Fact]
    public void TryPrepareConversionRequest_ValidationFailureUpdatesStaleSavedStatus()
    {
        string a2l = Path.Combine(_tempDir, "ecu.a2l");
        File.WriteAllText(a2l, "ASAP2_VERSION 1 61");

        var state = new ConversionUiState();
        state.SetInputPath(a2l);
        state.DisplayResult(new FileConversionResult
        {
            OutputPath = Path.Combine(_tempDir, "ecu.xdf"),
            Summary = new ConversionSummary
            {
                SourceFormat = MapFormat.A2l,
                TargetFormat = OutputFormat.Xdf,
                TotalItemsSeen = 1,
                MapsWritten = 1,
            },
        }, TimeSpan.FromMilliseconds(20));

        Assert.Equal("Saved ecu.xdf.", state.StatusText);

        state.SetRomBaseOverride("not-hex");
        bool ok = state.TryPrepareConversionRequest(out _, out string? error);

        Assert.False(ok);
        Assert.NotNull(error);
        Assert.Equal("Conversion failed.", state.StatusText);
    }
}
