using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MapPackCore;

namespace MapPackConverter.App;

internal sealed partial class MainWindow : Window
{
    private readonly ConversionUiState _state = new();
    private readonly string[] _startupArgs;
    private readonly IFilePicker _filePicker;

    private bool _suppressEvents;
    private bool _isLoaded;
    private bool _isClosed;
    private bool _isDialogOpen;
    private bool _detailsExpanded;

    public MainWindow() : this(null, null)
    {
    }

    public MainWindow(string[]? startupArgs, IFilePicker? filePicker = null)
    {
        _startupArgs = startupArgs ?? [];
        _filePicker = filePicker ?? FileDialogs.Default;

        InitializeComponent();
        WireEvents();
        SyncUiFromState();
    }

    private bool IsEditingDetails => DetailsTabs.IsVisible && DetailsTabs.IsKeyboardFocusWithin;

    private void WireEvents()
    {
        Opened += OnWindowOpened;
        Closing += OnWindowClosing;
        Closed += (_, _) => _isClosed = true;
        KeyDown += OnWindowKeyDown;
        ActualThemeVariantChanged += (_, _) => SyncUiFromState();

        // Avalonia DragOver/Drop events only route via Bubble; handledEventsToo ensures drops work over child controls.
        AddHandler(DragDrop.DragOverEvent, OnWindowDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnWindowDrop, RoutingStrategies.Bubble, handledEventsToo: true);

        InputPathBox.TextChanged += (_, _) =>
        {
            if (_suppressEvents)
                return;

            string text = InputPathBox.Text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text))
                _state.ClearInput();
            else
                _state.SetInputPath(text, editedByUser: true);

            SyncUiFromState();
        };

        BrowseInputButton.Click += (_, _) => _ = RunFilePickerAsync(
            () => _filePicker.PickInputFileAsync(this, _state.InputPath),
            file => _state.SetInputPath(file));

        BinPathBox.TextChanged += (_, _) =>
        {
            if (_suppressEvents)
                return;

            _state.SetBinPath(BinPathBox.Text ?? string.Empty);
            SyncUiFromState();
        };

        BrowseBinButton.Click += (_, _) => _ = RunFilePickerAsync(
            () => _filePicker.PickBinFileAsync(this, _state.BinPath, _state.InputPath),
            file => _state.SetBinPath(file));

        OutputPathBox.TextChanged += (_, _) =>
        {
            if (_suppressEvents)
                return;

            _state.SetOutputPath(OutputPathBox.Text ?? string.Empty, editedByUser: true);
            SyncUiFromState();
        };

        BrowseOutputButton.Click += (_, _) => _ = RunFilePickerAsync(
            () => _filePicker.PickOutputFileAsync(this, _state.TargetFormat, _state.OutputPath),
            file => _state.SetOutputPath(file, editedByUser: true));

        TargetXdfRadio.IsCheckedChanged += OnTargetRadioChanged;
        TargetKpRadio.IsCheckedChanged += OnTargetRadioChanged;

        KpNamingCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents || !_isLoaded)
                return;

            if (KpNamingCombo.SelectedItem is ComboBoxItem { Tag: string tag } &&
                Enum.TryParse<KpNaming>(tag, out KpNaming parsed))
            {
                _state.SetKpNaming(parsed, editedByUser: true);
            }
        };

        StrictEpkCheck.IsCheckedChanged += (_, _) =>
        {
            if (_suppressEvents)
                return;

            _state.SetStrictEpkCheck(StrictEpkCheck.IsChecked == true);
            SyncUiFromState();
        };

        RomBaseOverrideBox.TextChanged += (_, _) =>
        {
            if (_suppressEvents)
                return;

            bool hadError = _state.HasError;
            bool hadDetails = _state.DetailsVisible;
            _state.SetRomBaseOverride(RomBaseOverrideBox.Text ?? string.Empty);
            if (hadError || hadDetails != _state.DetailsVisible)
                SyncUiFromState();
        };

        WriteReportCheck.IsCheckedChanged += (_, _) =>
        {
            if (!_suppressEvents)
                _state.WriteReport = WriteReportCheck.IsChecked == true;
        };

        ConvertButton.Click += (_, _) => _ = RunConversionAsync();
        OpenFolderButton.Click += (_, _) => OpenOutputFolder();

        DetailsButton.Click += (_, _) =>
        {
            _state.SetDetailsVisible(!_state.DetailsVisible);
            SyncUiFromState();
        };

        FilterBox.TextChanged += (_, _) =>
        {
            if (_suppressEvents)
                return;

            _state.SetFilterText(FilterBox.Text ?? string.Empty);
            SkippedGrid.ItemsSource = _state.FilteredSkipped;
        };

        FilterBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                e.Handled = true;
        };

        DetailsTabs.SelectionChanged += (_, e) =>
        {
            if (!_suppressEvents && ReferenceEquals(e.Source, DetailsTabs))
                _state.SetActiveDetailsTab(DetailsTabs.SelectedIndex == 1 ? DetailsTabKind.Notes : DetailsTabKind.Skipped);
        };
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        _isLoaded = true;

        if (_startupArgs.Length > 0)
        {
            _state.LoadPaths(_startupArgs, showUnsupportedError: false);
            SyncUiFromState();
        }
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_state.IsRunning)
        {
            e.Cancel = true;
            _state.SetStatus("Please wait for the current conversion to finish...");
            StatusLabel.Text = _state.StatusText;
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter &&
            e.KeyModifiers == KeyModifiers.None &&
            !IsEditingDetails &&
            _state.CanConvert)
        {
            e.Handled = true;
            _ = RunConversionAsync();
        }
    }

    private void OnTargetRadioChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressEvents || !_isLoaded)
            return;

        if (sender is RadioButton { IsChecked: true } radio)
        {
            OutputFormat target = ReferenceEquals(radio, TargetKpRadio) ? OutputFormat.Kp292 : OutputFormat.Xdf;
            _state.SetTargetFormat(target);
            SyncUiFromState();
        }
    }

    private void OnWindowDragOver(object? sender, DragEventArgs e)
    {
        if (!HasDroppedFiles(e.DataTransfer))
            return;

        e.DragEffects = _state.IsRunning ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnWindowDrop(object? sender, DragEventArgs e)
    {
        if (!HasDroppedFiles(e.DataTransfer))
            return;

        e.Handled = true;
        if (_state.IsRunning)
            return;

        string[] paths = (e.DataTransfer.TryGetFiles() ?? [])
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!)
            .ToArray();

        if (paths.Length == 0)
            return;

        _state.LoadPaths(paths, showUnsupportedError: true);
        SyncUiFromState();
    }

    private static bool HasDroppedFiles(IDataTransfer data) =>
        data.Contains(DataFormat.File);

    private void OpenOutputFolder()
    {
        if (string.IsNullOrWhiteSpace(_state.LastOutputPath))
            return;

        try
        {
            PlatformShell.OpenContainingFolder(_state.LastOutputPath);
        }
        catch (Exception ex)
        {
            _state.ShowError($"Could not open output folder: {ex.Message}", statusMessage: "Could not open output folder.");
            SyncUiFromState();
        }
    }

    private async Task RunFilePickerAsync(Func<Task<string?>> pickAsync, Action<string> onSelected)
    {
        if (_state.IsRunning || _isDialogOpen || _isClosed)
            return;

        _isDialogOpen = true;
        try
        {
            string? file = await pickAsync();
            if (_isClosed || _state.IsRunning || string.IsNullOrEmpty(file))
                return;

            onSelected(file);
            SyncUiFromState();
        }
        catch (Exception ex)
        {
            if (!_isClosed)
            {
                _state.ShowError($"Could not open file dialog: {ex.Message}", statusMessage: "File dialog failed.");
                SyncUiFromState();
            }
        }
        finally
        {
            _isDialogOpen = false;
        }
    }

    private async Task RunConversionAsync()
    {
        if (_state.IsRunning)
            return;

        if (!_state.TryPrepareConversionRequest(out FileConversionRequest? request, out string? error) || request is null)
        {
            _state.ShowError(error ?? "Invalid conversion inputs.", statusMessage: "Conversion failed.");
            SyncUiFromState();
            return;
        }

        _state.SetBusy(true, "Converting map pack...");
        SyncUiFromState();

        var sw = Stopwatch.StartNew();
        FileConversionResult result;
        try
        {
            result = await Task.Run(() => Converter.ConvertFile(request)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            result = new FileConversionResult { Error = $"Unexpected conversion error: {ex.Message}" };
        }
        finally
        {
            sw.Stop();
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_isClosed)
                return;

            _state.SetBusy(false);
            _state.RefreshDetectedFormatIfChanged(request.InputPath);
            _state.DisplayResult(result, sw.Elapsed, request.BinPath);
            SyncUiFromState();
        });
    }

    private void SyncUiFromState()
    {
        bool previous = _suppressEvents;
        _suppressEvents = true;
        try
        {
            bool busy = _state.IsRunning;

            SetTextIfChanged(InputPathBox, _state.InputPath);
            InputPathBox.IsEnabled = !busy;
            BrowseInputButton.IsEnabled = !busy;

            bool showBin = _state.ShowBinSection;
            BinCaption.IsVisible = showBin;
            BinInputWrap.IsVisible = showBin;
            BrowseBinButton.IsVisible = showBin;
            BinPathBox.Watermark = _state.BinPlaceholderText;
            SetTextIfChanged(BinPathBox, _state.BinPath);
            BinPathBox.IsEnabled = !busy;
            BrowseBinButton.IsEnabled = !busy;

            bool hasBinSize = !string.IsNullOrEmpty(_state.BinSizeLabel);
            BinSizeLabel.IsVisible = showBin && hasBinSize;
            BinSizeLabel.Text = _state.BinSizeLabel ?? string.Empty;

            bool hasBinPrompt = !string.IsNullOrEmpty(_state.BinPromptText);
            BinPromptLabel.IsVisible = hasBinPrompt;
            BinPromptLabel.Text = _state.BinPromptText ?? string.Empty;

            SetTextIfChanged(OutputPathBox, _state.OutputPath);
            OutputPathBox.IsEnabled = !busy;
            BrowseOutputButton.IsEnabled = !busy;

            TargetXdfRadio.IsEnabled = !busy && _state.CanSelectXdf;
            TargetKpRadio.IsEnabled = !busy && _state.CanSelectKp;
            TargetXdfRadio.IsChecked = _state.TargetFormat == OutputFormat.Xdf;
            TargetKpRadio.IsChecked = _state.TargetFormat == OutputFormat.Kp292;

            bool showKp = _state.ShowKpNaming;
            KpNamingCaption.IsVisible = showKp;
            KpNamingCombo.IsVisible = showKp;
            KpNamingCombo.IsEnabled = !busy;
            SelectKpNaming(_state.KpNaming);

            bool showA2l = _state.ShowA2lOptions;
            A2lCaption.IsVisible = showA2l;
            A2lOptionsWrap.IsVisible = showA2l;
            StrictEpkCheck.IsEnabled = !busy;
            StrictEpkCheck.IsChecked = _state.StrictEpkCheck;
            RomBaseCaption.IsEnabled = _state.RomBaseOverrideEnabled;
            RomBaseOverrideBox.IsEnabled = _state.RomBaseOverrideEnabled;
            SetTextIfChanged(RomBaseOverrideBox, _state.RomBaseOverride);

            WriteReportCheck.IsChecked = _state.WriteReport;
            WriteReportCheck.IsEnabled = !busy;

            ProgressBar.IsVisible = busy;
            ConvertButton.IsEnabled = _state.CanConvert;

            bool showDetailsButton = false;
            if (_state.HasError)
            {
                StatusLabel.Text = _state.StatusText;
                StatusLabel.Foreground = ResolveBrush("StatusErrorBrush");
                FeedbackDetailLabel.Text = _state.ErrorMessage ?? string.Empty;
                FeedbackDetailLabel.Foreground = ResolveBrush("StatusErrorBrush");
                FeedbackDetailLabel.IsVisible = true;
                OpenFolderButton.IsVisible = false;
                showDetailsButton = _state.ShowErrorDetailsButton;
            }
            else if (_state.HasResult)
            {
                StatusLabel.Text = _state.ResultTitle ?? _state.StatusText;
                StatusLabel.Foreground = ResolveBrush("StatusSuccessBrush");
                FeedbackDetailLabel.Text = _state.ResultMeta ?? string.Empty;
                FeedbackDetailLabel.ClearValue(TextBlock.ForegroundProperty);
                FeedbackDetailLabel.IsVisible = !string.IsNullOrEmpty(_state.ResultMeta);
                OpenFolderButton.IsVisible = true;
                OpenFolderButton.IsEnabled = !busy;
                showDetailsButton = _state.ShowResultDetailsButton;
            }
            else
            {
                StatusLabel.Text = _state.StatusText;
                StatusLabel.ClearValue(TextBlock.ForegroundProperty);
                FeedbackDetailLabel.Text = string.Empty;
                FeedbackDetailLabel.IsVisible = false;
                OpenFolderButton.IsVisible = false;
            }

            ToolTip.SetTip(StatusLabel, StatusLabel.Text);

            bool detailsOpen = _state.DetailsVisible && showDetailsButton;
            DetailsButton.IsVisible = showDetailsButton;
            DetailsButton.Content = detailsOpen ? "Hide Details" : "Details";
            DetailsButton.IsEnabled = !busy;

            SkippedTab.Header = $"Skipped Maps ({_state.AllSkipped.Count:N0})";
            NotesTab.Header = $"Notes ({_state.NotesCount:N0})";
            SetTextIfChanged(FilterBox, _state.FilterText);
            SkippedGrid.ItemsSource = _state.FilteredSkipped;
            SetTextIfChanged(NotesArea, _state.NotesText);
            DetailsTabs.SelectedIndex = _state.ActiveDetailsTab == DetailsTabKind.Notes ? 1 : 0;

            UpdateDetailsExpansion(detailsOpen);
        }
        finally
        {
            _suppressEvents = previous;
        }
    }

    private void UpdateDetailsExpansion(bool expand)
    {
        DetailsTabs.IsVisible = expand;

        if (expand == _detailsExpanded)
            return;

        _detailsExpanded = expand;

        if (expand)
        {
            double chromeHeight = Math.Max(260, ChromePanel.Bounds.Height + 24);
            double maxWorkHeight = GetMaxWorkHeight();

            SizeToContent = SizeToContent.Manual;
            MinHeight = Math.Min(chromeHeight + 180, maxWorkHeight);
            Height = ConversionUiRules.ComputeDetailsWindowHeight(Bounds.Height, chromeHeight, maxWorkHeight);

            Dispatcher.UIThread.Post(ClampWindowToWorkArea, DispatcherPriority.Background);
        }
        else
        {
            MinHeight = 0;
            SizeToContent = SizeToContent.Height;
        }
    }

    private double GetMaxWorkHeight()
    {
        if (Screens.ScreenFromWindow(this) is { } screen)
        {
            double scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
            return Math.Max(420, (screen.WorkingArea.Height / scale) - 48);
        }

        return 760;
    }

    private void ClampWindowToWorkArea()
    {
        if (_isClosed || !IsVisible || WindowState != WindowState.Normal || Screens.ScreenFromWindow(this) is not { } screen)
            return;

        double scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
        double workTop = screen.WorkingArea.Y / scale;
        double workBottom = (screen.WorkingArea.Y + screen.WorkingArea.Height) / scale;
        double frameHeight = FrameSize?.Height ?? Bounds.Height;
        double currentTop = Position.Y / scale;

        double clampedTop = ConversionUiRules.ClampTopToWorkArea(currentTop, frameHeight, workTop, workBottom);
        int targetY = (int)Math.Round(clampedTop * scale);
        if (targetY != Position.Y)
            Position = new PixelPoint(Position.X, targetY);
    }

    private void SelectKpNaming(KpNaming naming)
    {
        string targetTag = naming.ToString();
        for (int i = 0; i < KpNamingCombo.Items.Count; i++)
        {
            if (KpNamingCombo.Items[i] is ComboBoxItem { Tag: string tag } &&
                string.Equals(tag, targetTag, StringComparison.Ordinal))
            {
                if (KpNamingCombo.SelectedIndex != i)
                    KpNamingCombo.SelectedIndex = i;
                return;
            }
        }
    }

    private IBrush? ResolveBrush(string resourceKey) =>
        this.TryFindResource(resourceKey, ActualThemeVariant, out object? resource) && resource is IBrush brush
            ? brush
            : null;

    private static void SetTextIfChanged(TextBox box, string value)
    {
        if (!string.Equals(box.Text ?? string.Empty, value, StringComparison.Ordinal))
            box.Text = value;
    }
}
