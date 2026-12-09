using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MapPackCore;
using Microsoft.Win32;

namespace MapPackConverter.App;

public partial class MainWindow : Window
{
    private string _inputPath = string.Empty;
    private MapFormat? _detectedInputFormat;
    private bool _outputPathEditedByUser;
    private bool _kpNamingEditedByUser;
    private bool _suppressUiEvents;
    private bool _forceShowBin;
    private bool _isRunning;
    private string? _lastOutputPath;
    private IReadOnlyList<SkippedRow> _allSkipped = [];

    public MainWindow()
    {
        InitializeComponent();
        SelectKpNaming(KpNaming.AsIs);
        UpdateDynamicControls();
        Loaded += MainWindow_Loaded;
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        string[] args = Environment.GetCommandLineArgs();
        if (args.Length > 1)
            LoadPaths(args[1..], showUnsupportedError: false);
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (_isRunning)
        {
            e.Cancel = true;
            StatusText.Text = "Please wait for the current conversion to finish...";
        }
    }

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        // Let normal text dragging inside TextBoxes pass through untouched.
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        if (!_isRunning)
        {
            e.Effects = DragDropEffects.Copy;
            SetDropHighlight(true);
        }
        else
        {
            e.Effects = DragDropEffects.None;
            SetDropHighlight(false);
        }

        e.Handled = true;
    }

    private void Window_PreviewDragLeave(object sender, DragEventArgs e)
    {
        Point pos = e.GetPosition(this);
        if (pos.X > 0 && pos.Y > 0 && pos.X < ActualWidth && pos.Y < ActualHeight)
            return;

        SetDropHighlight(false);
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        SetDropHighlight(false);

        if (_isRunning || !e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped || dropped.Length == 0)
            return;

        LoadPaths(dropped, showUnsupportedError: true);
    }

    private void LoadPaths(string[] paths, bool showUnsupportedError)
    {
        string? mapFile = null;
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

            if (ext is ".a2l" or ".kp" or ".xdf" || DetectFileFormat(path) is not null)
                mapFile ??= path;
        }

        if (mapFile is not null)
            SetInputPath(mapFile);

        if (binFile is not null)
        {
            if (!string.IsNullOrWhiteSpace(_inputPath))
            {
                _forceShowBin = true;
                UpdateDynamicControls();
                BinPathBox.Text = binFile;
            }
            else if (showUnsupportedError)
            {
                ShowError("Drop a map pack (.a2l, .kp, or .xdf) first, or drop it together with the .bin file.");
            }
        }
        else if (mapFile is null && showUnsupportedError)
        {
            ShowError("Unsupported file dropped. Please drop an .a2l, .kp, .xdf, or .bin file.");
        }
    }

    private void BrowseInputButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select Input Map Pack",
            Filter = "Map Packs (*.a2l;*.kp;*.xdf)|*.a2l;*.kp;*.xdf|ASAM A2L (*.a2l)|*.a2l|WinOLS KP (*.kp)|*.kp|TunerPro XDF (*.xdf)|*.xdf|All Files (*.*)|*.*",
        };

        if (!string.IsNullOrEmpty(_inputPath))
        {
            string? dir = Path.GetDirectoryName(_inputPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                dialog.InitialDirectory = dir;
        }

        if (dialog.ShowDialog(this) == true)
            SetInputPath(dialog.FileName);
    }

    private void ClearInputButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning)
            return;

        _inputPath = string.Empty;
        _detectedInputFormat = null;
        _outputPathEditedByUser = false;
        _kpNamingEditedByUser = false;
        _forceShowBin = false;
        _lastOutputPath = null;
        _allSkipped = [];

        _suppressUiEvents = true;
        try
        {
            BinPathBox.Text = string.Empty;
            OutputPathBox.Text = string.Empty;
            FilterBox.Text = string.Empty;
            SelectKpNaming(KpNaming.AsIs);
        }
        finally
        {
            _suppressUiEvents = false;
        }

        ClearError();
        HideBinPrompt();
        HideResults();
        UpdateTargetSelectionForInput();
        UpdateDynamicControls();
        StatusText.Text = "Ready";
    }

    private void BrowseBinButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select ECU BIN File",
            Filter = "ECU BIN Files (*.bin;*.ori)|*.bin;*.ori|All Files (*.*)|*.*",
        };

        if (!string.IsNullOrEmpty(_inputPath))
        {
            string? dir = Path.GetDirectoryName(_inputPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                dialog.InitialDirectory = dir;
        }

        if (dialog.ShowDialog(this) == true)
            BinPathBox.Text = dialog.FileName;
    }

    private void BrowseOutputButton_Click(object sender, RoutedEventArgs e)
    {
        bool isKp = TargetKpRadio.IsChecked == true;
        var dialog = new SaveFileDialog
        {
            Title = "Save Converted Map Pack As",
            Filter = isKp
                ? "WinOLS Map Pack (*.kp)|*.kp|All Files (*.*)|*.*"
                : "TunerPro XDF (*.xdf)|*.xdf|All Files (*.*)|*.*",
            DefaultExt = isKp ? ".kp" : ".xdf",
        };

        string current = OutputPathBox.Text.Trim();
        if (!string.IsNullOrEmpty(current))
        {
            string? dir = Path.GetDirectoryName(current);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                dialog.InitialDirectory = dir;
            dialog.FileName = Path.GetFileName(current);
        }

        if (dialog.ShowDialog(this) == true)
        {
            _outputPathEditedByUser = true;
            _suppressUiEvents = true;
            try
            {
                OutputPathBox.Text = dialog.FileName;
            }
            finally
            {
                _suppressUiEvents = false;
            }

            UpdateOutputPlaceholder();
        }
    }

    private void SetInputPath(string path)
    {
        string trimmed = path.Trim();
        bool changed = !string.Equals(trimmed, _inputPath, StringComparison.OrdinalIgnoreCase);

        _inputPath = trimmed;
        _outputPathEditedByUser = false;
        ClearError();
        HideBinPrompt();
        HideResults();

        if (changed)
        {
            _kpNamingEditedByUser = false;
            _forceShowBin = false;
            if (!string.IsNullOrEmpty(BinPathBox.Text))
            {
                _suppressUiEvents = true;
                try
                {
                    BinPathBox.Text = string.Empty;
                }
                finally
                {
                    _suppressUiEvents = false;
                }
            }
        }
        else if (string.IsNullOrWhiteSpace(BinPathBox.Text))
        {
            _forceShowBin = false;
        }

        _detectedInputFormat = string.IsNullOrEmpty(_inputPath) ? null : DetectFileFormat(_inputPath);

        UpdateTargetSelectionForInput();
        UpdateDefaultKpNaming();
        UpdateDynamicControls();
        SyncOutputPathForTarget();
        UpdateReadyStatusText();
    }

    private void BinPathBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateBinSizeBadge();

        if (_suppressUiEvents)
            return;

        bool wasErrorOnly = ErrorBanner.Visibility == Visibility.Visible && ResultBanner.Visibility != Visibility.Visible;
        ClearError();
        HideBinPrompt();
        if (wasErrorOnly && DetailsCard.Visibility == Visibility.Visible)
            SetDetailsVisible(false);
    }

    private void OutputPathBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateOutputPlaceholder();

        if (_suppressUiEvents)
            return;

        _outputPathEditedByUser = !string.IsNullOrWhiteSpace(OutputPathBox.Text);
        ClearError();
    }

    private void OutputPathBox_FocusChanged(object sender, KeyboardFocusChangedEventArgs e) =>
        UpdateOutputPlaceholder();

    private void TargetFormatRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded)
            return;

        ClearError();
        HideResults();
        UpdateDefaultKpNaming();
        UpdateDynamicControls();
        SyncOutputPathForTarget();
        UpdateReadyStatusText();
    }

    private void KpNamingCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded)
            return;

        _kpNamingEditedByUser = true;
    }

    private void StrictEpkCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (RomBaseOverrideBox is not null)
            RomBaseOverrideBox.IsEnabled = StrictEpkCheck.IsChecked != true;
    }

    private void AdvancedExpander_Expanded(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;

        if (DetailsCard.Visibility == Visibility.Visible)
            EnsureDetailsRoom();
        else
            ClampWindowToWorkArea();
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateFilterPlaceholder();
        ApplySkippedFilter();
    }

    private void FilterBox_FocusChanged(object sender, KeyboardFocusChangedEventArgs e) =>
        UpdateFilterPlaceholder();

    private void FilterBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Keep Enter inside the filter box from triggering the default Convert button.
        if (e.Key == Key.Enter)
            e.Handled = true;
    }

    private void ToggleDetailsButton_Click(object sender, RoutedEventArgs e) =>
        SetDetailsVisible(DetailsCard.Visibility != Visibility.Visible);

    private void OpenOutputFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastOutputPath))
            return;

        try
        {
            if (File.Exists(_lastOutputPath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_lastOutputPath}\"")
                {
                    UseShellExecute = true,
                });
            }
            else if (Path.GetDirectoryName(_lastOutputPath) is { } dir && Directory.Exists(dir))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"")
                {
                    UseShellExecute = true,
                });
            }
        }
        catch (Exception ex)
        {
            ShowError($"Could not open output folder: {ex.Message}");
        }
    }

    private async void ConvertButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning)
            return;

        ClearError();
        HideResults();

        string inputPath = _inputPath.Trim();
        string outputPath = OutputPathBox.Text.Trim();
        string? binPath = BinSection.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(BinPathBox.Text)
            ? BinPathBox.Text.Trim()
            : null;

        if (string.IsNullOrEmpty(inputPath))
        {
            ShowError("Please select an input map pack file (.a2l, .kp, or .xdf).");
            return;
        }

        if (string.IsNullOrEmpty(outputPath))
        {
            ApplySuggestedOutputPath();
            outputPath = OutputPathBox.Text.Trim();
            if (string.IsNullOrEmpty(outputPath))
            {
                ShowError("Please specify an output file path.");
                return;
            }
        }

        A2lOptions a2lOptions = new();
        if (A2lOptionsPanel.Visibility == Visibility.Visible)
        {
            bool strict = StrictEpkCheck.IsChecked == true;
            uint? manualBase = null;
            if (!strict && !string.IsNullOrWhiteSpace(RomBaseOverrideBox.Text))
            {
                if (!TryParseHexUInt(RomBaseOverrideBox.Text.Trim(), out uint parsedBase))
                {
                    ShowError("ROM base override must be a valid hex address (for example: 0x80000000).");
                    return;
                }

                manualBase = parsedBase;
            }

            a2lOptions = new A2lOptions(
                BinMatch: strict ? A2lBinMatch.Strict : A2lBinMatch.Relaxed,
                ManualRomBaseOverride: manualBase);
        }

        OutputFormat targetFormat = TargetKpRadio.IsChecked == true ? OutputFormat.Kp292 : OutputFormat.Xdf;
        KpNaming kpNaming = SelectedKpNaming();
        string? reportPath = WriteReportCheck.IsChecked == true ? outputPath + ".report.json" : null;

        var request = new FileConversionRequest
        {
            InputPath = inputPath,
            BinPath = binPath,
            OutputPath = outputPath,
            OutputFormat = targetFormat,
            // Let ConvertFile detect format from the bytes on disk rather than a cached UI guess.
            InputFormatOverride = null,
            KpNaming = kpNaming,
            A2lOptions = a2lOptions,
            ReportPath = reportPath,
        };

        SetBusy(true, "Converting map pack...");
        var sw = Stopwatch.StartNew();

        FileConversionResult result;
        try
        {
            result = await Task.Run(() => Converter.ConvertFile(request));
        }
        catch (Exception ex)
        {
            result = new FileConversionResult { Error = $"Unexpected conversion error: {ex.Message}" };
        }
        finally
        {
            sw.Stop();
            SetBusy(false);
        }

        RefreshDetectedFormatIfChanged(inputPath);
        DisplayResult(result, sw.Elapsed);
    }

    private void DisplayResult(FileConversionResult result, TimeSpan elapsed)
    {
        PopulateSkippedAndNotes(result.Skipped, result.Notes);
        bool hasDetails = result.Skipped.Count > 0 || result.Notes.Count > 0;

        if (!result.IsSuccess || result.Summary is null)
        {
            _lastOutputPath = null;
            ResultBanner.Visibility = Visibility.Collapsed;
            ToggleDetailsButton.Visibility = Visibility.Collapsed;

            if (result.NeedsBin)
            {
                _forceShowBin = true;
                BinPromptText.Text = result.Error is not null &&
                                     result.Error.Contains("REGION", StringComparison.OrdinalIgnoreCase)
                    ? "This XDF does not specify a BIN size (<REGION size>). Select the matching BIN file above, then click Convert again."
                    : "A matching ECU BIN file is required. Select the BIN file above, then click Convert again.";
                BinPromptText.Visibility = Visibility.Visible;
                UpdateDynamicControls();
            }

            ShowError(result.Error ?? "Conversion failed.", showDetailsToggle: hasDetails);
            if (hasDetails)
                DetailsTabs.SelectedItem = result.Skipped.Count > 0 ? SkippedTab : NotesTab;

            SetDetailsVisible(false);
            StatusText.Text = "Conversion failed.";
            return;
        }

        ClearError();
        HideBinPrompt();
        _lastOutputPath = result.OutputPath;

        // If a KP file skipped maps because cumulative axes require the matching BIN, reveal the BIN picker.
        if (_detectedInputFormat == MapFormat.Kp &&
            string.IsNullOrWhiteSpace(BinPathBox.Text) &&
            result.Skipped.Any(s => s.Reason.Contains("BIN file", StringComparison.OrdinalIgnoreCase)))
        {
            _forceShowBin = true;
            BinPromptText.Text = "Some maps were skipped because their cumulative axes require the matching ECU BIN file. Select the BIN file above and click Convert again.";
            BinPromptText.Visibility = Visibility.Visible;
            UpdateDynamicControls();
        }

        ConversionSummary s = result.Summary;
        string fileName = !string.IsNullOrEmpty(result.OutputPath)
            ? Path.GetFileName(result.OutputPath)
            : "output";
        ResultTitleText.Text = $"Converted to {fileName} in {elapsed.TotalSeconds:0.00}s";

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

        ResultMetaText.Text = string.Join("  •  ", parts);
        ResultBanner.Visibility = Visibility.Visible;
        ToggleDetailsButton.Visibility = hasDetails ? Visibility.Visible : Visibility.Collapsed;
        if (hasDetails)
            DetailsTabs.SelectedItem = result.Skipped.Count > 0 ? SkippedTab : NotesTab;

        SetDetailsVisible(false);
        StatusText.Text = $"Saved {fileName}.";
    }

    private void PopulateSkippedAndNotes(IReadOnlyList<SkippedItem> skipped, IReadOnlyList<string> notes)
    {
        var rows = new List<SkippedRow>(skipped.Count);
        for (int i = 0; i < skipped.Count; i++)
        {
            SkippedItem item = skipped[i];
            rows.Add(new SkippedRow(i + 1, item.Name, item.Reason));
        }

        _allSkipped = rows;
        SkippedTab.Header = $"Skipped Maps ({rows.Count:N0})";
        FilterBox.Text = string.Empty;
        ApplySkippedFilter();

        NotesTab.Header = $"Notes ({notes.Count:N0})";
        NotesBox.Text = notes.Count == 0
            ? "No notes."
            : string.Join(Environment.NewLine, notes.Select((n, idx) => $"{idx + 1}. {n}"));
    }

    private void ApplySkippedFilter()
    {
        string query = FilterBox.Text.Trim();
        if (string.IsNullOrEmpty(query))
        {
            SkippedGrid.ItemsSource = _allSkipped;
            return;
        }

        SkippedGrid.ItemsSource = _allSkipped
            .Where(r =>
                r.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.Reason.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private void SetDetailsVisible(bool visible)
    {
        string buttonLabel = visible ? "Hide details" : "Details";
        ToggleDetailsButton.Content = buttonLabel;
        ErrorDetailsButton.Content = buttonLabel;

        if (!visible)
        {
            DetailsCard.Visibility = Visibility.Collapsed;
            if (WindowState == WindowState.Normal)
            {
                Rect workArea = SystemParameters.WorkArea;
                double maxWorkHeight = Math.Max(480, workArea.Height - 40);
                MinHeight = 0;
                MaxHeight = maxWorkHeight;
                SizeToContent = SizeToContent.Height;
                ClampWindowToWorkArea();
            }
            return;
        }

        DetailsCard.Visibility = Visibility.Visible;
        EnsureDetailsRoom();
    }

    private void EnsureDetailsRoom()
    {
        if (WindowState != WindowState.Normal)
            return;

        UpdateLayout();

        Rect workArea = SystemParameters.WorkArea;
        double maxWorkHeight = Math.Max(480, workArea.Height - 40);
        double chromeHeight = MeasureChromeHeight();
        double desired = Math.Max(chromeHeight + 250, 660);

        MaxHeight = double.PositiveInfinity;
        MinHeight = Math.Min(520, maxWorkHeight);
        SizeToContent = SizeToContent.Manual;
        Height = Math.Min(Math.Max(ActualHeight, desired), maxWorkHeight);
        ClampWindowToWorkArea();
    }

    private double MeasureChromeHeight()
    {
        double nonClientHeight = Math.Max(36, ActualHeight - RootGrid.ActualHeight);
        double sum = RootGrid.Margin.Top + RootGrid.Margin.Bottom + nonClientHeight;
        for (int row = 0; row <= 5; row++)
            sum += RootGrid.RowDefinitions[row].ActualHeight;
        return sum;
    }

    private void ClampWindowToWorkArea()
    {
        if (WindowState != WindowState.Normal || !IsLoaded)
            return;

        UpdateLayout();
        Rect workArea = SystemParameters.WorkArea;
        double effectiveHeight = double.IsNaN(Height) ? ActualHeight : Height;
        if (Top + effectiveHeight > workArea.Bottom)
            Top = Math.Max(workArea.Top, workArea.Bottom - effectiveHeight);
        if (Top < workArea.Top)
            Top = workArea.Top;
    }

    private void HideResults()
    {
        ResultBanner.Visibility = Visibility.Collapsed;
        ToggleDetailsButton.Visibility = Visibility.Collapsed;
        ErrorDetailsButton.Visibility = Visibility.Collapsed;
        SetDetailsVisible(false);
    }

    private void UpdateTargetSelectionForInput()
    {
        _suppressUiEvents = true;
        try
        {
            switch (_detectedInputFormat)
            {
                case MapFormat.Kp:
                    TargetXdfRadio.IsEnabled = true;
                    TargetKpRadio.IsEnabled = false;
                    TargetXdfRadio.IsChecked = true;
                    break;

                case MapFormat.Xdf:
                    TargetXdfRadio.IsEnabled = false;
                    TargetKpRadio.IsEnabled = true;
                    TargetKpRadio.IsChecked = true;
                    break;

                case MapFormat.A2l:
                    TargetXdfRadio.IsEnabled = true;
                    TargetKpRadio.IsEnabled = true;
                    if (TargetXdfRadio.IsChecked != true && TargetKpRadio.IsChecked != true)
                        TargetXdfRadio.IsChecked = true;
                    break;

                default:
                    TargetXdfRadio.IsEnabled = true;
                    TargetKpRadio.IsEnabled = true;
                    break;
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void UpdateDefaultKpNaming()
    {
        if (TargetKpRadio.IsChecked != true || _kpNamingEditedByUser)
            return;

        KpNaming defaultNaming = _detectedInputFormat == MapFormat.A2l
            ? KpNaming.DescriptionAsName
            : KpNaming.AsIs;

        _suppressUiEvents = true;
        try
        {
            SelectKpNaming(defaultNaming);
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void UpdateDynamicControls()
    {
        bool hasInput = !string.IsNullOrWhiteSpace(_inputPath);

        DropZonePanel.Visibility = hasInput ? Visibility.Collapsed : Visibility.Visible;
        LoadedFileCard.Visibility = hasInput ? Visibility.Visible : Visibility.Collapsed;
        ConvertButton.IsEnabled = !_isRunning && hasInput;

        if (hasInput)
        {
            InputFileNameText.Text = Path.GetFileName(_inputPath);
            InputFilePathText.Text = _inputPath;
            InputFilePathText.ToolTip = _inputPath;

            (string shortTag, string badgeLabel) = _detectedInputFormat switch
            {
                MapFormat.A2l => ("A2L", "ASAM A2L"),
                MapFormat.Kp => ("KP", "WinOLS KP → TunerPro XDF"),
                MapFormat.Xdf => ("XDF", "TunerPro XDF → WinOLS KP"),
                _ => ("?", "Unknown format"),
            };

            FileTypeShortText.Text = shortTag;
            FormatBadgeText.Text = badgeLabel;
        }

        // Only show the Convert to toggle on startup, A2L, or unknown files; KP and XDF targets are automatic.
        bool showTargetChoice = !hasInput || _detectedInputFormat is MapFormat.A2l or null;
        Visibility targetVis = showTargetChoice ? Visibility.Visible : Visibility.Collapsed;
        TargetFormatLabel.Visibility = targetVis;
        TargetFormatPanel.Visibility = targetVis;

        // BIN row: shown for A2L, when a BIN was explicitly attached, or when conversion requires one.
        bool showBin = hasInput && (_detectedInputFormat == MapFormat.A2l || _forceShowBin);
        BinSection.Visibility = showBin ? Visibility.Visible : Visibility.Collapsed;
        UpdateBinSizeBadge();

        // Advanced options: only relevant controls visible.
        KpNamingPanel.Visibility = TargetKpRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        A2lOptionsPanel.Visibility = _detectedInputFormat == MapFormat.A2l ? Visibility.Visible : Visibility.Collapsed;
        RomBaseOverrideBox.IsEnabled = !_isRunning && StrictEpkCheck.IsChecked != true;

        UpdateOutputPlaceholder();
        UpdateFilterPlaceholder();
    }

    private void UpdateReadyStatusText()
    {
        if (string.IsNullOrWhiteSpace(_inputPath))
        {
            StatusText.Text = "Ready";
            return;
        }

        string target = TargetKpRadio.IsChecked == true ? "WinOLS KP (format 292)" : "TunerPro XDF";
        string source = _detectedInputFormat switch
        {
            MapFormat.A2l => "A2L",
            MapFormat.Kp => "WinOLS KP",
            MapFormat.Xdf => "TunerPro XDF",
            _ => "file",
        };
        StatusText.Text = $"Ready to convert {source} → {target}";
    }

    private void UpdateOutputPlaceholder()
    {
        if (OutputPlaceholderText is not null)
        {
            bool show = string.IsNullOrEmpty(OutputPathBox.Text) && !OutputPathBox.IsKeyboardFocused;
            OutputPlaceholderText.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void UpdateFilterPlaceholder()
    {
        if (FilterPlaceholderText is not null)
        {
            bool show = string.IsNullOrEmpty(FilterBox.Text) && !FilterBox.IsKeyboardFocused;
            FilterPlaceholderText.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void UpdateBinSizeBadge()
    {
        string binPath = BinPathBox.Text.Trim();
        if (BinSection.Visibility == Visibility.Visible && !string.IsNullOrEmpty(binPath) && File.Exists(binPath))
        {
            try
            {
                long len = new FileInfo(binPath).Length;
                BinSizeBadgeText.Text = FormatByteSize(len);
                BinSizeBadge.Visibility = Visibility.Visible;
                return;
            }
            catch
            {
                // Ignore transient file access errors while typing.
            }
        }

        BinSizeBadge.Visibility = Visibility.Collapsed;
    }

    private void SetDropHighlight(bool active)
    {
        if (DropZonePanel.Visibility != Visibility.Visible)
            return;

        string key = active ? "AccentFillColorDefaultBrush" : "ControlStrongStrokeColorDefaultBrush";
        DropZoneOutline.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, key);
        DropZoneOutline.Opacity = active ? 1.0 : 0.45;
    }

    private void SyncOutputPathForTarget()
    {
        if (!_outputPathEditedByUser)
            ApplySuggestedOutputPath();
        else
            UpdateOutputExtensionIfMatching();
    }

    private void RefreshDetectedFormatIfChanged(string inputPath)
    {
        if (!string.Equals(_inputPath.Trim(), inputPath, StringComparison.Ordinal))
            return;

        MapFormat? refreshed = string.IsNullOrEmpty(inputPath) ? null : DetectFileFormat(inputPath);
        if (refreshed == _detectedInputFormat)
            return;

        _detectedInputFormat = refreshed;
        UpdateTargetSelectionForInput();
        UpdateDefaultKpNaming();
        UpdateDynamicControls();
        SyncOutputPathForTarget();
    }

    private void ApplySuggestedOutputPath()
    {
        string inputPath = _inputPath.Trim();
        if (string.IsNullOrEmpty(inputPath))
            return;

        try
        {
            string? dir = Path.GetDirectoryName(inputPath);
            string stem = Path.GetFileNameWithoutExtension(inputPath);
            if (string.IsNullOrEmpty(stem))
                return;

            string ext = TargetKpRadio.IsChecked == true ? ".kp" : ".xdf";
            string candidate = string.IsNullOrEmpty(dir) ? stem + ext : Path.Combine(dir, stem + ext);

            // Never suggest a path identical to the input file.
            if (string.Equals(Path.GetFullPath(candidate), Path.GetFullPath(inputPath), StringComparison.OrdinalIgnoreCase))
            {
                candidate = string.IsNullOrEmpty(dir)
                    ? stem + "_converted" + ext
                    : Path.Combine(dir, stem + "_converted" + ext);
            }

            _suppressUiEvents = true;
            try
            {
                OutputPathBox.Text = candidate;
            }
            finally
            {
                _suppressUiEvents = false;
            }

            UpdateOutputPlaceholder();
        }
        catch
        {
            // Ignore malformed partially-typed paths.
        }
    }

    private void UpdateOutputExtensionIfMatching()
    {
        string current = OutputPathBox.Text.Trim();
        if (string.IsNullOrEmpty(current))
            return;

        string targetExt = TargetKpRadio.IsChecked == true ? ".kp" : ".xdf";
        string currentExt = Path.GetExtension(current);
        if (currentExt.Equals(".kp", StringComparison.OrdinalIgnoreCase) ||
            currentExt.Equals(".xdf", StringComparison.OrdinalIgnoreCase))
        {
            _suppressUiEvents = true;
            try
            {
                OutputPathBox.Text = Path.ChangeExtension(current, targetExt);
            }
            finally
            {
                _suppressUiEvents = false;
            }

            UpdateOutputPlaceholder();
        }
    }

    private void SetBusy(bool busy, string? statusMessage = null)
    {
        _isRunning = busy;
        ConvertButton.IsEnabled = !busy && !string.IsNullOrWhiteSpace(_inputPath);
        BrowseDropButton.IsEnabled = !busy;
        BrowseInputButton.IsEnabled = !busy;
        ClearInputButton.IsEnabled = !busy;
        BinPathBox.IsEnabled = !busy;
        OutputPathBox.IsEnabled = !busy;
        BrowseBinButton.IsEnabled = !busy;
        BrowseOutputButton.IsEnabled = !busy;
        KpNamingCombo.IsEnabled = !busy;
        StrictEpkCheck.IsEnabled = !busy;
        RomBaseOverrideBox.IsEnabled = !busy && StrictEpkCheck.IsChecked != true;
        WriteReportCheck.IsEnabled = !busy;
        ToggleDetailsButton.IsEnabled = !busy;
        ErrorDetailsButton.IsEnabled = !busy;
        OpenOutputFolderButton.IsEnabled = !busy;
        ProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;

        if (!busy)
        {
            UpdateTargetSelectionForInput();
        }
        else
        {
            TargetXdfRadio.IsEnabled = false;
            TargetKpRadio.IsEnabled = false;
        }

        if (statusMessage is not null)
            StatusText.Text = statusMessage;
    }

    private void ShowError(string message, bool showDetailsToggle = false)
    {
        ErrorBannerText.Text = message;
        ErrorDetailsButton.Visibility = showDetailsToggle ? Visibility.Visible : Visibility.Collapsed;
        ErrorBanner.Visibility = Visibility.Visible;
    }

    private void ClearError()
    {
        ErrorBannerText.Text = string.Empty;
        ErrorDetailsButton.Visibility = Visibility.Collapsed;
        ErrorBanner.Visibility = Visibility.Collapsed;
    }

    private void HideBinPrompt()
    {
        BinPromptText.Text = string.Empty;
        BinPromptText.Visibility = Visibility.Collapsed;
    }

    private KpNaming SelectedKpNaming()
    {
        if (KpNamingCombo.SelectedItem is ComboBoxItem { Tag: string tag } &&
            Enum.TryParse<KpNaming>(tag, out KpNaming parsed))
        {
            return parsed;
        }

        return KpNaming.AsIs;
    }

    private void SelectKpNaming(KpNaming naming)
    {
        string targetTag = naming.ToString();
        foreach (object item in KpNamingCombo.Items)
        {
            if (item is ComboBoxItem cbi && string.Equals(cbi.Tag as string, targetTag, StringComparison.Ordinal))
            {
                KpNamingCombo.SelectedItem = cbi;
                return;
            }
        }

        if (KpNamingCombo.Items.Count > 0)
            KpNamingCombo.SelectedIndex = 0;
    }

    private static MapFormat? DetectFileFormat(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                byte[] buffer = new byte[4096];
                int read;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    read = fs.Read(buffer, 0, buffer.Length);

                return Converter.DetectFormat(path, buffer.AsSpan(0, read));
            }
        }
        catch
        {
            // Fall back to extension-only detection if the file cannot be opened yet.
        }

        return Converter.DetectFormat(path, ReadOnlySpan<byte>.Empty);
    }

    private static bool TryParseHexUInt(string text, out uint value)
    {
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            text = text[2..];

        return uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }

    private static string FormatByteSize(long bytes)
    {
        if (bytes >= 1024 * 1024)
            return $"{bytes / (1024.0 * 1024.0):0.##} MB";
        if (bytes >= 1024)
            return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes} B";
    }

    private sealed record SkippedRow(int Number, string Name, string Reason);
}
