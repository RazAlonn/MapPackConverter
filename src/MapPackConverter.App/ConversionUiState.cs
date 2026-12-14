using MapPackCore;

namespace MapPackConverter.App;

internal enum DetailsTabKind
{
    Skipped,
    Notes,
}

/// <summary>UI-agnostic state and transition rules for the converter window.</summary>
internal sealed class ConversionUiState
{
    private bool _outputPathEditedByUser;
    private bool _kpNamingEditedByUser;
    private bool _forceShowBin;
    private bool _binRequiredByResult;

    public string InputPath { get; private set; } = string.Empty;
    public MapFormat? DetectedInputFormat { get; private set; }
    public OutputFormat TargetFormat { get; private set; } = OutputFormat.Xdf;
    public bool CanSelectXdf { get; private set; } = true;
    public bool CanSelectKp { get; private set; } = true;
    public string OutputPath { get; private set; } = string.Empty;
    public string BinPath { get; private set; } = string.Empty;
    public string? BinSizeLabel { get; private set; }
    public string? BinPromptText { get; private set; }
    public KpNaming KpNaming { get; private set; } = KpNaming.AsIs;
    public bool StrictEpkCheck { get; private set; }
    public string RomBaseOverride { get; private set; } = string.Empty;
    public bool WriteReport { get; set; }
    public bool IsRunning { get; private set; }
    public string StatusText { get; private set; } = "Ready";

    public string? ErrorMessage { get; private set; }
    public bool ShowErrorDetailsButton { get; private set; }

    public string? ResultTitle { get; private set; }
    public string? ResultMeta { get; private set; }
    public bool ShowResultDetailsButton { get; private set; }
    public string? LastOutputPath { get; private set; }

    public bool DetailsVisible { get; private set; }
    public DetailsTabKind ActiveDetailsTab { get; private set; } = DetailsTabKind.Skipped;
    public IReadOnlyList<SkippedRow> AllSkipped { get; private set; } = [];
    public IReadOnlyList<SkippedRow> FilteredSkipped { get; private set; } = [];
    public string FilterText { get; private set; } = string.Empty;
    public int NotesCount { get; private set; }
    public string NotesText { get; private set; } = "No notes.";

    public bool HasInput => !string.IsNullOrWhiteSpace(InputPath);
    public bool CanConvert => !IsRunning && HasInput;
    public bool ShowTargetChoice => !HasInput || DetectedInputFormat is MapFormat.A2l or null;
    public bool ShowBinSection => HasInput && (DetectedInputFormat == MapFormat.A2l || _forceShowBin);
    public bool IsBinRequired => DetectedInputFormat == MapFormat.A2l || _binRequiredByResult;
    public string BinPlaceholderText => IsBinRequired
        ? "Required matching ECU .bin file"
        : "Optional matching ECU .bin file";
    public bool ShowKpNaming => TargetFormat == OutputFormat.Kp292;
    public bool ShowA2lOptions => DetectedInputFormat == MapFormat.A2l;
    public bool RomBaseOverrideEnabled => !IsRunning && !StrictEpkCheck;
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool HasResult => !string.IsNullOrEmpty(ResultTitle);

    public string InputFileName => HasInput ? Path.GetFileName(InputPath.Trim()) : string.Empty;
    public (string ShortTag, string BadgeLabel) InputFormatBadge => ConversionUiRules.FormatBadge(DetectedInputFormat);

    public void LoadPaths(string[] paths, bool showUnsupportedError)
    {
        var (mapFile, binFile) = ConversionUiRules.ClassifyDroppedPaths(paths);

        if (mapFile is not null)
            SetInputPath(mapFile);

        if (binFile is not null)
        {
            if (HasInput)
            {
                _forceShowBin = true;
                SetBinPath(binFile);
            }
            else if (showUnsupportedError)
            {
                ShowError(
                    "Drop a map pack (.a2l, .kp, or .xdf) first, or drop it together with the .bin file.",
                    statusMessage: "Map pack required.");
            }
        }
        else if (mapFile is null && showUnsupportedError)
        {
            ShowError(
                "Unsupported file dropped. Please drop an .a2l, .kp, .xdf, or .bin file.",
                statusMessage: "Unsupported file.");
        }
    }

    public void SetInputPath(string path, bool editedByUser = false)
    {
        string trimmed = path.Trim();
        StringComparison pathCmp = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        bool changed = !string.Equals(trimmed, InputPath.Trim(), pathCmp);

        // Preserve raw text while typing so trailing spaces aren't deleted mid-entry.
        InputPath = editedByUser ? path : trimmed;

        if (editedByUser && !changed)
            return;

        ClearError();
        CloseErrorOnlyDetails();
        HideBinPrompt();

        if (changed)
        {
            _outputPathEditedByUser = false;
            _kpNamingEditedByUser = false;
            _forceShowBin = false;
            _binRequiredByResult = false;
            BinPath = string.Empty;
            HideResults();
        }
        else if (string.IsNullOrWhiteSpace(BinPath))
        {
            _forceShowBin = false;
            _binRequiredByResult = false;
        }

        DetectedInputFormat = string.IsNullOrEmpty(trimmed) ? null : ConversionUiRules.DetectFileFormat(trimmed);

        UpdateTargetSelectionForInput();
        UpdateDefaultKpNaming();
        SyncBinVisibilityAndSize();
        SyncOutputPathForTarget();
        UpdateReadyStatusText();
    }

    public void ClearInput()
    {
        if (IsRunning)
            return;

        InputPath = string.Empty;
        DetectedInputFormat = null;
        _outputPathEditedByUser = false;
        _kpNamingEditedByUser = false;
        _forceShowBin = false;
        _binRequiredByResult = false;
        LastOutputPath = null;
        AllSkipped = [];
        FilteredSkipped = [];
        FilterText = string.Empty;
        NotesCount = 0;
        NotesText = "No notes.";
        BinPath = string.Empty;
        BinSizeLabel = null;
        OutputPath = string.Empty;
        KpNaming = KpNaming.AsIs;

        ClearError();
        HideBinPrompt();
        HideResults();
        UpdateTargetSelectionForInput();
        StatusText = "Ready";
    }

    public void SetTargetFormat(OutputFormat target)
    {
        if (TargetFormat == target)
            return;

        TargetFormat = target;
        ClearError();
        HideResults();
        UpdateDefaultKpNaming();
        SyncOutputPathForTarget();
        UpdateReadyStatusText();
    }

    public void SetOutputPath(string text, bool editedByUser)
    {
        OutputPath = text;
        if (!editedByUser)
            return;

        _outputPathEditedByUser = !string.IsNullOrWhiteSpace(text);
        ClearError();
        CloseErrorOnlyDetails();
    }

    public void SetBinPath(string text)
    {
        BinPath = text;
        UpdateBinSizeBadge();
        ClearError();
        HideBinPrompt();
        CloseErrorOnlyDetails();
    }

    public void SetKpNaming(KpNaming naming, bool editedByUser = true)
    {
        KpNaming = naming;
        if (editedByUser)
            _kpNamingEditedByUser = true;
    }

    public void SetStrictEpkCheck(bool strict)
    {
        StrictEpkCheck = strict;
        ClearError();
        CloseErrorOnlyDetails();
        if (!HasResult && !IsRunning)
            UpdateReadyStatusText();
    }

    public void SetRomBaseOverride(string text)
    {
        RomBaseOverride = text;
        ClearError();
        CloseErrorOnlyDetails();
        if (!HasResult && !IsRunning)
            UpdateReadyStatusText();
    }

    public void SetFilterText(string text)
    {
        FilterText = text;
        FilteredSkipped = ConversionUiRules.FilterSkippedRows(AllSkipped, FilterText);
    }

    public void SetDetailsVisible(bool visible) => DetailsVisible = visible;

    public void SetActiveDetailsTab(DetailsTabKind tab) => ActiveDetailsTab = tab;

    public void SetBusy(bool busy, string? statusMessage = null)
    {
        IsRunning = busy;
        if (statusMessage is not null)
            StatusText = statusMessage;
    }

    public void SetStatus(string statusMessage) => StatusText = statusMessage;

    public void ShowError(string message, bool showDetailsToggle = false, string? statusMessage = null)
    {
        if (!showDetailsToggle)
            DetailsVisible = false;

        ErrorMessage = message;
        ShowErrorDetailsButton = showDetailsToggle;
        StatusText = statusMessage ?? "Error.";
    }

    public void ClearError()
    {
        ErrorMessage = null;
        ShowErrorDetailsButton = false;
    }

    public void RefreshDetectedFormatIfChanged(string inputPath)
    {
        if (!string.Equals(InputPath.Trim(), inputPath, StringComparison.Ordinal))
            return;

        MapFormat? refreshed = string.IsNullOrEmpty(inputPath) ? null : ConversionUiRules.DetectFileFormat(inputPath);
        if (refreshed == DetectedInputFormat)
            return;

        DetectedInputFormat = refreshed;
        _binRequiredByResult = false;
        UpdateTargetSelectionForInput();
        UpdateDefaultKpNaming();
        SyncBinVisibilityAndSize();
        SyncOutputPathForTarget();
    }

    public bool TryBuildA2lOptions(out A2lOptions options, out string? error)
    {
        bool strict = StrictEpkCheck;
        uint? manualBase = null;

        if (ShowA2lOptions && !strict && !string.IsNullOrWhiteSpace(RomBaseOverride))
        {
            if (!ConversionUiRules.TryParseHexUInt(RomBaseOverride.Trim(), out uint parsedBase))
            {
                options = new A2lOptions();
                error = "ROM base override must be a valid hex address (for example: 0x80000000).";
                return false;
            }

            manualBase = parsedBase;
        }

        options = new A2lOptions(
            BinMatch: strict ? A2lBinMatch.Strict : A2lBinMatch.Relaxed,
            ManualRomBaseOverride: manualBase);
        error = null;
        return true;
    }

    public bool TryPrepareConversionRequest(out FileConversionRequest? request, out string? error)
    {
        ClearError();
        HideBinPrompt();
        HideResults();

        string inputPath = InputPath.Trim();
        string outputPath = OutputPath.Trim();
        string? binPath = ShowBinSection && !string.IsNullOrWhiteSpace(BinPath)
            ? BinPath.Trim()
            : null;

        if (string.IsNullOrEmpty(inputPath))
        {
            request = null;
            error = "Please select an input map pack file (.a2l, .kp, or .xdf).";
            StatusText = "Conversion failed.";
            return false;
        }

        if (string.IsNullOrEmpty(outputPath))
        {
            ApplySuggestedOutputPath();
            outputPath = OutputPath.Trim();
            if (string.IsNullOrEmpty(outputPath))
            {
                request = null;
                error = "Please specify an output file path.";
                StatusText = "Conversion failed.";
                return false;
            }
        }

        if (!TryBuildA2lOptions(out A2lOptions a2lOptions, out string? a2lOptionsError))
        {
            request = null;
            error = a2lOptionsError;
            StatusText = "Conversion failed.";
            return false;
        }

        string? reportPath = WriteReport ? outputPath + ".report.json" : null;

        request = new FileConversionRequest
        {
            InputPath = inputPath,
            BinPath = binPath,
            OutputPath = outputPath,
            OutputFormat = TargetFormat,
            // Let ConvertFile detect format from the bytes on disk rather than a cached UI guess.
            InputFormatOverride = null,
            KpNaming = KpNaming,
            A2lOptions = a2lOptions,
            ReportPath = reportPath,
        };
        error = null;
        return true;
    }

    public void DisplayResult(FileConversionResult result, TimeSpan elapsed, string? sentBinPath = null)
    {
        PopulateSkippedAndNotes(result.Skipped, result.Notes);
        bool hasDetails = result.Skipped.Count > 0 || result.Notes.Count > 0;

        if (!result.IsSuccess || result.Summary is null)
        {
            LastOutputPath = null;
            ResultTitle = null;
            ResultMeta = null;
            ShowResultDetailsButton = false;

            if (result.NeedsBin)
            {
                _forceShowBin = true;
                _binRequiredByResult = true;
                BinPromptText = ConversionUiRules.MissingBinPromptText(result.Error);
                SyncBinVisibilityAndSize();
            }
            else
            {
                HideBinPrompt();
                _binRequiredByResult = false;
            }

            ShowError(result.Error ?? "Conversion failed.", showDetailsToggle: hasDetails);
            if (hasDetails)
                ActiveDetailsTab = result.Skipped.Count > 0 ? DetailsTabKind.Skipped : DetailsTabKind.Notes;

            DetailsVisible = false;
            StatusText = "Conversion failed.";
            return;
        }

        ClearError();
        HideBinPrompt();
        _binRequiredByResult = false;
        LastOutputPath = result.OutputPath;

        if (ConversionUiRules.NeedsCumulativeBinPrompt(DetectedInputFormat, sentBinPath ?? string.Empty, result.Skipped))
        {
            _forceShowBin = true;
            BinPromptText = "Some maps were skipped because their cumulative axes require the matching ECU BIN file. Select the BIN file above and click Convert again.";
            SyncBinVisibilityAndSize();
        }

        string fileName = !string.IsNullOrEmpty(result.OutputPath)
            ? Path.GetFileName(result.OutputPath)
            : "output";
        ResultTitle = $"Converted to {fileName} in {elapsed.TotalSeconds:0.00}s";
        ResultMeta = ConversionUiRules.FormatResultMeta(result);
        ShowResultDetailsButton = hasDetails;
        if (hasDetails)
            ActiveDetailsTab = result.Skipped.Count > 0 ? DetailsTabKind.Skipped : DetailsTabKind.Notes;

        DetailsVisible = false;
        StatusText = $"Saved {fileName}.";
    }

    private void PopulateSkippedAndNotes(IReadOnlyList<SkippedItem> skipped, IReadOnlyList<string> notes)
    {
        AllSkipped = ConversionUiRules.BuildSkippedRows(skipped);
        FilterText = string.Empty;
        FilteredSkipped = AllSkipped;
        NotesCount = notes.Count;
        NotesText = ConversionUiRules.FormatNotesText(notes);
    }

    private void UpdateTargetSelectionForInput()
    {
        switch (DetectedInputFormat)
        {
            case MapFormat.Kp:
                CanSelectXdf = true;
                CanSelectKp = false;
                TargetFormat = OutputFormat.Xdf;
                break;

            case MapFormat.Xdf:
                CanSelectXdf = false;
                CanSelectKp = true;
                TargetFormat = OutputFormat.Kp292;
                break;

            default:
                CanSelectXdf = true;
                CanSelectKp = true;
                break;
        }
    }

    private void UpdateDefaultKpNaming()
    {
        if (TargetFormat != OutputFormat.Kp292 || _kpNamingEditedByUser)
            return;

        KpNaming = DetectedInputFormat == MapFormat.A2l
            ? KpNaming.DescriptionAsName
            : KpNaming.AsIs;
    }

    private void SyncBinVisibilityAndSize()
    {
        if (!ShowBinSection && !string.IsNullOrEmpty(BinPath))
            BinPath = string.Empty;

        UpdateBinSizeBadge();
    }

    private void UpdateBinSizeBadge()
    {
        string binPath = BinPath.Trim();
        if (ShowBinSection && !string.IsNullOrEmpty(binPath) && File.Exists(binPath))
        {
            try
            {
                long len = new FileInfo(binPath).Length;
                BinSizeLabel = ConversionUiRules.FormatByteSize(len);
                return;
            }
            catch
            {
                // Ignore transient file access errors while typing.
            }
        }

        BinSizeLabel = null;
    }

    private void SyncOutputPathForTarget()
    {
        if (!_outputPathEditedByUser)
            ApplySuggestedOutputPath();
        else
            UpdateOutputExtensionIfMatching();
    }

    private void ApplySuggestedOutputPath()
    {
        OutputPath = ConversionUiRules.TrySuggestOutputPath(InputPath, TargetFormat) ?? string.Empty;
    }

    private void UpdateOutputExtensionIfMatching()
    {
        string? updated = ConversionUiRules.TrySwapOutputExtension(OutputPath, TargetFormat, InputPath);
        if (updated is not null)
            OutputPath = updated;
    }

    private void UpdateReadyStatusText() =>
        StatusText = ConversionUiRules.FormatReadyStatus(InputPath, DetectedInputFormat, TargetFormat);

    private void HideResults()
    {
        ResultTitle = null;
        ResultMeta = null;
        ShowResultDetailsButton = false;
        DetailsVisible = false;
    }

    private void CloseErrorOnlyDetails()
    {
        if (!HasResult && DetailsVisible)
            DetailsVisible = false;
    }

    private void HideBinPrompt() => BinPromptText = null;
}
