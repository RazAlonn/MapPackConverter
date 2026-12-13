using System.ComponentModel;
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
        StateChanged += MainWindow_StateChanged;
        Deactivated += MainWindow_Deactivated;
        PreviewKeyDown += MainWindow_PreviewKeyDown;
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        string[] args = Environment.GetCommandLineArgs();
        if (args.Length > 1)
            LoadPaths(args[1..], showUnsupportedError: false);
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Normal && IsLoaded)
            SetDetailsVisible(DetailsCard.Visibility == Visibility.Visible);
    }

    private void MainWindow_Deactivated(object? sender, EventArgs e) =>
        SetDropHighlight(false);

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            SetDropHighlight(false);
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

    internal void LoadPaths(string[] paths, bool showUnsupportedError)
    {
        var (mapFile, binFile) = ConversionUiRules.ClassifyDroppedPaths(paths);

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

        if (ConversionUiRules.TryResolveInitialDirectory(_inputPath) is { } dir)
            dialog.InitialDirectory = dir;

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

        WithSuppressedUiEvents(() =>
        {
            BinPathBox.Text = string.Empty;
            OutputPathBox.Text = string.Empty;
            FilterBox.Text = string.Empty;
            SelectKpNaming(KpNaming.AsIs);
        });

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

        if ((ConversionUiRules.TryResolveInitialDirectory(BinPathBox.Text)
            ?? ConversionUiRules.TryResolveInitialDirectory(_inputPath)) is { } dir)
        {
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
            if (ConversionUiRules.TryResolveInitialDirectory(current) is { } dir)
                dialog.InitialDirectory = dir;
            dialog.FileName = Path.GetFileName(current);
        }

        if (dialog.ShowDialog(this) == true)
        {
            _outputPathEditedByUser = true;
            WithSuppressedUiEvents(() => OutputPathBox.Text = dialog.FileName);
            UpdateOutputPlaceholder();
        }
    }

    internal void SetInputPath(string path)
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
                WithSuppressedUiEvents(() => BinPathBox.Text = string.Empty);
        }
        else if (string.IsNullOrWhiteSpace(BinPathBox.Text))
        {
            _forceShowBin = false;
        }

        _detectedInputFormat = string.IsNullOrEmpty(_inputPath) ? null : ConversionUiRules.DetectFileFormat(_inputPath);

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

        ClearError();
        HideBinPrompt();
        CloseErrorOnlyDetails();
    }

    private void OutputPathBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateOutputPlaceholder();

        if (_suppressUiEvents)
            return;

        _outputPathEditedByUser = !string.IsNullOrWhiteSpace(OutputPathBox.Text);
        ClearError();
        CloseErrorOnlyDetails();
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

    private void UpdateTargetSelectionForInput()
    {
        WithSuppressedUiEvents(() =>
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
        });
    }

    private void UpdateDefaultKpNaming()
    {
        if (TargetKpRadio.IsChecked != true || _kpNamingEditedByUser)
            return;

        KpNaming defaultNaming = _detectedInputFormat == MapFormat.A2l
            ? KpNaming.DescriptionAsName
            : KpNaming.AsIs;

        WithSuppressedUiEvents(() => SelectKpNaming(defaultNaming));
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

            var (shortTag, badgeLabel) = ConversionUiRules.FormatBadge(_detectedInputFormat);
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
        if (!showBin && !string.IsNullOrEmpty(BinPathBox.Text))
            WithSuppressedUiEvents(() => BinPathBox.Text = string.Empty);
        UpdateBinSizeBadge();

        // Advanced options: only relevant controls visible.
        KpNamingPanel.Visibility = TargetKpRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        A2lOptionsPanel.Visibility = _detectedInputFormat == MapFormat.A2l ? Visibility.Visible : Visibility.Collapsed;
        RomBaseOverrideBox.IsEnabled = !_isRunning && StrictEpkCheck.IsChecked != true;

        UpdateOutputPlaceholder();
        UpdateFilterPlaceholder();
    }

    private void UpdateReadyStatusText() =>
        StatusText.Text = ConversionUiRules.FormatReadyStatus(_inputPath, _detectedInputFormat, SelectedOutputFormat());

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
                BinSizeBadgeText.Text = ConversionUiRules.FormatByteSize(len);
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
        if (active && DropZonePanel.Visibility != Visibility.Visible)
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

    internal void RefreshDetectedFormatIfChanged(string inputPath)
    {
        if (!string.Equals(_inputPath.Trim(), inputPath, StringComparison.Ordinal))
            return;

        MapFormat? refreshed = string.IsNullOrEmpty(inputPath) ? null : ConversionUiRules.DetectFileFormat(inputPath);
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
        string? candidate = ConversionUiRules.TrySuggestOutputPath(_inputPath, SelectedOutputFormat());
        WithSuppressedUiEvents(() => OutputPathBox.Text = candidate ?? string.Empty);
        UpdateOutputPlaceholder();
    }

    private void UpdateOutputExtensionIfMatching()
    {
        string? updated = ConversionUiRules.TrySwapOutputExtension(OutputPathBox.Text, SelectedOutputFormat(), _inputPath);
        if (updated is null)
            return;

        WithSuppressedUiEvents(() => OutputPathBox.Text = updated);
        UpdateOutputPlaceholder();
    }

    private OutputFormat SelectedOutputFormat() =>
        TargetKpRadio.IsChecked == true ? OutputFormat.Kp292 : OutputFormat.Xdf;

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

    private void WithSuppressedUiEvents(Action action)
    {
        bool previous = _suppressUiEvents;
        _suppressUiEvents = true;
        try
        {
            action();
        }
        finally
        {
            _suppressUiEvents = previous;
        }
    }
}
