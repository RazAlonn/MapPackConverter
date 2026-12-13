using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;
using MapPackConverter.App;
using MapPackCore;

namespace MapPackConverter.App.Tests;

public sealed class MainWindowTests : IDisposable
{
    private readonly string _tempDir;

    public MainWindowTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MapPackConverter_MainWindow_" + Guid.NewGuid().ToString("N"));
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

        RunOnSta(() =>
        {
            var window = new MainWindow();

            window.SetInputPath(firstFile);
            Assert.Equal(Path.Combine(_tempDir, "first.xdf"), window.OutputPathBox.Text);

            window.SetInputPath(dotFile);
            Assert.Equal(Path.Combine(_tempDir, "MapPack.xdf"), window.OutputPathBox.Text);

            // A root directory has no filename, so OutputPathBox must be cleared rather than staying stale.
            window.SetInputPath(Path.GetPathRoot(_tempDir)!);
            Assert.Empty(window.OutputPathBox.Text);
        });
    }

    [Fact]
    public void ErrorOnlyDetailsCard_ClosesOnOutputEditAndUnsupportedDrop()
    {
        string unsupportedFile = Path.Combine(_tempDir, "notes.txt");
        File.WriteAllText(unsupportedFile, "plain text");

        RunOnSta(() =>
        {
            var window = new MainWindow();

            window.ShowError("Conversion failed.", showDetailsToggle: true);
            window.SetDetailsVisible(true);
            Assert.Equal(Visibility.Visible, window.DetailsCard.Visibility);

            window.OutputPathBox.Text = Path.Combine(_tempDir, "edited.xdf");
            Assert.Equal(Visibility.Collapsed, window.DetailsCard.Visibility);
            Assert.Equal(Visibility.Collapsed, window.ErrorBanner.Visibility);

            window.ShowError("Conversion failed.", showDetailsToggle: true);
            window.SetDetailsVisible(true);
            Assert.Equal(Visibility.Visible, window.DetailsCard.Visibility);

            window.LoadPaths([unsupportedFile], showUnsupportedError: true);
            Assert.Equal(Visibility.Visible, window.ErrorBanner.Visibility);
            Assert.Equal(Visibility.Collapsed, window.ErrorDetailsButton.Visibility);
            Assert.Equal(Visibility.Collapsed, window.DetailsCard.Visibility);
        });
    }

    [Fact]
    public void TryBuildA2lOptions_UsesRelaxedDefaultWhenPanelCollapsed()
    {
        RunOnSta(() =>
        {
            var window = new MainWindow();

            Assert.Equal(Visibility.Collapsed, window.A2lOptionsPanel.Visibility);
            Assert.False(window.StrictEpkCheck.IsChecked);

            // Hidden invalid ROM base text must be ignored while A2lOptionsPanel is collapsed.
            window.RomBaseOverrideBox.Text = "not-valid-hex";

            bool ok = window.TryBuildA2lOptions(out A2lOptions options, out string? error);
            Assert.True(ok);
            Assert.Null(error);
            Assert.Equal(A2lBinMatch.Relaxed, options.BinMatch);
            Assert.Null(options.ManualRomBaseOverride);

            window.StrictEpkCheck.IsChecked = true;
            Assert.True(window.TryBuildA2lOptions(out A2lOptions strictOptions, out _));
            Assert.Equal(A2lBinMatch.Strict, strictOptions.BinMatch);
        });
    }

    [Fact]
    public void InPlaceA2lToKp_ClearsHiddenBinPathAndUsesSentBinForPrompt()
    {
        string samplePath = Path.Combine(_tempDir, "sample.a2l");
        string binPath = Path.Combine(_tempDir, "ecu.bin");
        File.WriteAllText(samplePath, "ASAP2_VERSION 1 61");
        File.WriteAllBytes(binPath, [0x00, 0x01, 0x02, 0x03]);

        RunOnSta(() =>
        {
            var window = new MainWindow();

            window.SetInputPath(samplePath);
            Assert.Equal(Visibility.Visible, window.BinSection.Visibility);

            window.BinPathBox.Text = binPath;
            Assert.Equal(binPath, window.BinPathBox.Text);

            // Overwrite the same path with WinOLS KP bytes and refresh format detection.
            File.WriteAllBytes(samplePath, [0x0B, 0x00, 0x00, 0x00, .. "WinOLS File\0"u8]);
            window.RefreshDetectedFormatIfChanged(samplePath);

            Assert.Equal(Visibility.Collapsed, window.BinSection.Visibility);
            Assert.Empty(window.BinPathBox.Text);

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
            window.DisplayResult(result, TimeSpan.FromMilliseconds(50), sentBinPath: binPath);
            Assert.Equal(Visibility.Collapsed, window.BinPromptText.Visibility);
            Assert.Equal(Visibility.Collapsed, window.BinSection.Visibility);

            // Without a sent BIN, the cumulative-axis prompt reveals the BIN section.
            window.DisplayResult(result, TimeSpan.FromMilliseconds(50), sentBinPath: null);
            Assert.Equal(Visibility.Visible, window.BinPromptText.Visibility);
            Assert.Equal(Visibility.Visible, window.BinSection.Visibility);
        });
    }

    private static void RunOnSta(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
            ExceptionDispatchInfo.Capture(captured).Throw();
    }
}
