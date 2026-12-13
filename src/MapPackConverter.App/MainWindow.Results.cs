using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using MapPackCore;

namespace MapPackConverter.App;

public partial class MainWindow
{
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

        if (!TryBuildA2lOptions(out A2lOptions a2lOptions, out string? a2lOptionsError))
        {
            ShowError(a2lOptionsError!);
            return;
        }

        OutputFormat targetFormat = SelectedOutputFormat();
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
        DisplayResult(result, sw.Elapsed, binPath);
    }

    internal bool TryBuildA2lOptions(out A2lOptions options, out string? error)
    {
        bool strict = StrictEpkCheck.IsChecked == true;
        uint? manualBase = null;

        if (A2lOptionsPanel.Visibility == Visibility.Visible &&
            !strict &&
            !string.IsNullOrWhiteSpace(RomBaseOverrideBox.Text))
        {
            if (!ConversionUiRules.TryParseHexUInt(RomBaseOverrideBox.Text.Trim(), out uint parsedBase))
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

    internal void DisplayResult(FileConversionResult result, TimeSpan elapsed, string? sentBinPath = null)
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
                BinPromptText.Text = ConversionUiRules.MissingBinPromptText(result.Error);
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
        if (ConversionUiRules.NeedsCumulativeBinPrompt(_detectedInputFormat, sentBinPath ?? string.Empty, result.Skipped))
        {
            _forceShowBin = true;
            BinPromptText.Text = "Some maps were skipped because their cumulative axes require the matching ECU BIN file. Select the BIN file above and click Convert again.";
            BinPromptText.Visibility = Visibility.Visible;
            UpdateDynamicControls();
        }

        string fileName = !string.IsNullOrEmpty(result.OutputPath)
            ? Path.GetFileName(result.OutputPath)
            : "output";
        ResultTitleText.Text = $"Converted to {fileName} in {elapsed.TotalSeconds:0.00}s";
        ResultMetaText.Text = ConversionUiRules.FormatResultMeta(result);
        ResultBanner.Visibility = Visibility.Visible;
        ToggleDetailsButton.Visibility = hasDetails ? Visibility.Visible : Visibility.Collapsed;
        if (hasDetails)
            DetailsTabs.SelectedItem = result.Skipped.Count > 0 ? SkippedTab : NotesTab;

        SetDetailsVisible(false);
        StatusText.Text = $"Saved {fileName}.";
    }

    private void PopulateSkippedAndNotes(IReadOnlyList<SkippedItem> skipped, IReadOnlyList<string> notes)
    {
        _allSkipped = ConversionUiRules.BuildSkippedRows(skipped);
        SkippedTab.Header = $"Skipped Maps ({_allSkipped.Count:N0})";
        FilterBox.Text = string.Empty;
        ApplySkippedFilter();

        NotesTab.Header = $"Notes ({notes.Count:N0})";
        NotesBox.Text = ConversionUiRules.FormatNotesText(notes);
    }

    private void ApplySkippedFilter() =>
        SkippedGrid.ItemsSource = ConversionUiRules.FilterSkippedRows(_allSkipped, FilterBox.Text);

    internal void SetDetailsVisible(bool visible)
    {
        string buttonLabel = visible ? "Hide details" : "Details";
        ToggleDetailsButton.Content = buttonLabel;
        ErrorDetailsButton.Content = buttonLabel;

        if (!visible)
        {
            DetailsCard.Visibility = Visibility.Collapsed;
            if (WindowState == WindowState.Normal)
            {
                Rect workArea = GetCurrentMonitorWorkArea();
                double maxWorkHeight = Math.Max(480, workArea.Height - 40);
                MinHeight = 0;
                MaxHeight = maxWorkHeight;
                SizeToContent = SizeToContent.Height;
                ClampWindowToWorkArea();
            }
            return;
        }

        if (WindowState != WindowState.Normal)
        {
            DetailsCard.Visibility = Visibility.Visible;
            return;
        }

        // Measure chrome before showing DetailsCard so large tables do not inflate
        // ActualHeight while SizeToContent is still Height.
        UpdateLayout();
        double chromeHeight = MeasureChromeHeight();
        double currentHeight = SizeToContent == SizeToContent.Manual ? ActualHeight : chromeHeight;

        DetailsCard.Visibility = Visibility.Visible;
        EnsureDetailsRoom(chromeHeight, currentHeight);
    }

    private void EnsureDetailsRoom(double? measuredChromeHeight = null, double? baselineHeight = null)
    {
        if (WindowState != WindowState.Normal)
            return;

        if (measuredChromeHeight is null)
            UpdateLayout();

        Rect workArea = GetCurrentMonitorWorkArea();
        double maxWorkHeight = Math.Max(480, workArea.Height - 40);
        double chromeHeight = measuredChromeHeight ?? MeasureChromeHeight();
        double currentHeight = baselineHeight ?? ActualHeight;

        MaxHeight = double.PositiveInfinity;
        MinHeight = Math.Min(520, maxWorkHeight);
        SizeToContent = SizeToContent.Manual;
        Height = ConversionUiRules.ComputeDetailsWindowHeight(currentHeight, chromeHeight, maxWorkHeight);
        ClampWindowToWorkArea();
    }

    private double MeasureChromeHeight()
    {
        double verticalMargin = RootGrid.Margin.Top + RootGrid.Margin.Bottom;
        double nonClientHeight = Math.Max(36, ActualHeight - (RootGrid.ActualHeight + verticalMargin));
        double sum = verticalMargin + nonClientHeight;
        for (int row = 0; row <= 5; row++)
            sum += RootGrid.RowDefinitions[row].ActualHeight;
        return sum;
    }

    private void ClampWindowToWorkArea()
    {
        if (WindowState != WindowState.Normal || !IsLoaded)
            return;

        UpdateLayout();
        Rect workArea = GetCurrentMonitorWorkArea();
        double effectiveHeight = double.IsNaN(Height) ? ActualHeight : Height;
        double clampedTop = ConversionUiRules.ClampTopToWorkArea(Top, effectiveHeight, workArea.Top, workArea.Bottom);
        if (!clampedTop.Equals(Top))
            Top = clampedTop;
    }

    private Rect GetCurrentMonitorWorkArea()
    {
        if (PresentationSource.FromVisual(this) is { CompositionTarget: { } target })
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != 0)
            {
                nint monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
                if (monitor != 0)
                {
                    var info = new MonitorInfo { CbSize = (uint)Marshal.SizeOf<MonitorInfo>() };
                    if (GetMonitorInfoW(monitor, ref info))
                    {
                        Matrix toDip = target.TransformFromDevice;
                        Point topLeft = toDip.Transform(new Point(info.RcWork.Left, info.RcWork.Top));
                        Point bottomRight = toDip.Transform(new Point(info.RcWork.Right, info.RcWork.Bottom));
                        if (bottomRight.X > topLeft.X && bottomRight.Y > topLeft.Y)
                            return new Rect(topLeft, bottomRight);
                    }
                }
            }
        }

        return SystemParameters.WorkArea;
    }

    private const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint CbSize;
        public Win32Rect RcMonitor;
        public Win32Rect RcWork;
        public uint DwFlags;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint hMonitor, ref MonitorInfo lpmi);

    private void HideResults()
    {
        ResultBanner.Visibility = Visibility.Collapsed;
        ToggleDetailsButton.Visibility = Visibility.Collapsed;
        ErrorDetailsButton.Visibility = Visibility.Collapsed;
        SetDetailsVisible(false);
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

    private void CloseErrorOnlyDetails()
    {
        if (ResultBanner.Visibility != Visibility.Visible && DetailsCard.Visibility == Visibility.Visible)
            SetDetailsVisible(false);
    }

    internal void ShowError(string message, bool showDetailsToggle = false)
    {
        if (!showDetailsToggle)
            CloseErrorOnlyDetails();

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
}
