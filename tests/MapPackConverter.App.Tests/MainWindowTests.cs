using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MapPackCore;

namespace MapPackConverter.App.Tests;

public static class HeadlessTestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true });
}

public sealed class HeadlessSessionFixture : IDisposable
{
    public HeadlessUnitTestSession Session { get; } = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestAppBuilder));

    public void Dispose() => Session.Dispose();
}

[CollectionDefinition("AvaloniaHeadless")]
public sealed class AvaloniaHeadlessCollection : ICollectionFixture<HeadlessSessionFixture>;

[Collection("AvaloniaHeadless")]
public sealed class MainWindowTests : IDisposable
{
    private readonly HeadlessUnitTestSession _session;
    private readonly string _tempDir;

    public MainWindowTests(HeadlessSessionFixture fixture)
    {
        _session = fixture.Session;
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
    public async Task DragAndDrop_LoadsDroppedMapPackOverInputTextBox()
    {
        string a2lPath = Path.Combine(_tempDir, "dropped.a2l");
        File.WriteAllText(a2lPath, "ASAP2_VERSION 1 61\n");

        await _session.Dispatch(() =>
        {
            var win = new MainWindow();
            try
            {
                win.Show();
                Dispatcher.UIThread.RunJobs();

                var inputBox = win.FindControl<TextBox>("InputPathBox")!;
                var convertBtn = win.FindControl<Button>("ConvertButton")!;

                Type bclFileType = typeof(IStorageProvider).Assembly.GetType(
                    "Avalonia.Platform.Storage.FileIO.BclStorageFile",
                    throwOnError: true)!;
                var storageFile = (IStorageFile)Activator.CreateInstance(bclFileType, [new FileInfo(a2lPath)])!;

                var data = new DataTransfer();
                data.Add(DataTransferItem.CreateFile(storageFile));

                Point dropPoint = new Point(inputBox.Bounds.Width / 2, inputBox.Bounds.Height / 2);

                var dragOver = new DragEventArgs(DragDrop.DragOverEvent, data, inputBox, dropPoint, KeyModifiers.None)
                {
                    DragEffects = DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link,
                };
                inputBox.RaiseEvent(dragOver);
                Assert.True(dragOver.Handled);
                Assert.Equal(DragDropEffects.Copy, dragOver.DragEffects);

                var drop = new DragEventArgs(DragDrop.DropEvent, data, inputBox, dropPoint, KeyModifiers.None)
                {
                    DragEffects = DragDropEffects.Copy,
                };
                inputBox.RaiseEvent(drop);
                Dispatcher.UIThread.RunJobs();

                Assert.True(drop.Handled);
                Assert.Equal(a2lPath, inputBox.Text);
                Assert.True(convertBtn.IsEnabled);
            }
            finally
            {
                win.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task InputPathBox_PreservesTypedSpacesAndKeepsNeedsBinVisible()
    {
        string regionlessXdf = Path.Combine(_tempDir, "no_region.xdf");
        File.WriteAllText(regionlessXdf, """
            <XDFFORMAT version="1.80">
              <XDFHEADER />
              <XDFTABLE uniqueid="0x1">
                <title>Table1</title>
                <XDFAXIS id="x"><indexcount>1</indexcount><EMBEDDEDDATA mmedelementsizebits="8" mmedcolcount="1" /><LABEL index="0" value="0" /></XDFAXIS>
                <XDFAXIS id="y"><indexcount>1</indexcount><EMBEDDEDDATA mmedelementsizebits="8" mmedrowcount="1" /><LABEL index="0" value="0" /></XDFAXIS>
                <XDFAXIS id="z"><EMBEDDEDDATA mmedaddress="0x10" mmedelementsizebits="8" mmedrowcount="1" mmedcolcount="1" /></XDFAXIS>
              </XDFTABLE>
            </XDFFORMAT>
            """);

        await _session.Dispatch(() =>
        {
            var win = new MainWindow();
            try
            {
                win.Show();
                Dispatcher.UIThread.RunJobs();

                var inputBox = win.FindControl<TextBox>("InputPathBox")!;
                var convertBtn = win.FindControl<Button>("ConvertButton")!;
                var binInputWrap = win.FindControl<DockPanel>("BinInputWrap")!;

                // 1. Typing spaces sequentially must not strip them.
                inputBox.Focus();
                foreach (char ch in @"C:\My Maps\test.a2l")
                {
                    win.KeyTextInput(ch.ToString());
                    Dispatcher.UIThread.RunJobs();
                }
                Assert.Equal(@"C:\My Maps\test.a2l", inputBox.Text);

                // 2. Backspace after a space deletes only one character.
                inputBox.Text = @"C:\My M";
                inputBox.CaretIndex = inputBox.Text.Length;
                Dispatcher.UIThread.RunJobs();
                win.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(@"C:\My ", inputBox.Text);

                // 3. Trailing space after NeedsBin failure must not collapse the BIN row.
                inputBox.Text = regionlessXdf;
                inputBox.CaretIndex = inputBox.Text.Length;
                Dispatcher.UIThread.RunJobs();

                convertBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WaitUntil(() => binInputWrap.IsVisible);
                Assert.True(binInputWrap.IsVisible);

                inputBox.Focus();
                inputBox.CaretIndex = inputBox.Text!.Length;
                win.KeyTextInput(" ");
                Dispatcher.UIThread.RunJobs();
                Assert.True(binInputWrap.IsVisible);
            }
            finally
            {
                win.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task DetailsExpansion_ClosingImmediatelyAndEnterOnTabHeaderAreSafe()
    {
        string xdfPath = Path.Combine(_tempDir, "with_skipped.xdf");
        string outKpPath = Path.Combine(_tempDir, "with_skipped.kp");
        WriteSampleXdfWithSkipped(xdfPath);

        await _session.Dispatch(() =>
        {
            // Part A: Closing immediately after expanding Details must not throw ObjectDisposedException.
            var win1 = new MainWindow();
            win1.Show();
            Dispatcher.UIThread.RunJobs();

            var input1 = win1.FindControl<TextBox>("InputPathBox")!;
            var convert1 = win1.FindControl<Button>("ConvertButton")!;
            var details1 = win1.FindControl<Button>("DetailsButton")!;
            input1.Text = xdfPath;
            Dispatcher.UIThread.RunJobs();

            convert1.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => details1.IsVisible);

            details1.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            win1.Close();
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Background);

            // Part B: Pressing Enter on Details tab headers must not trigger re-conversion.
            var win2 = new MainWindow();
            try
            {
                win2.Show();
                Dispatcher.UIThread.RunJobs();

                var input2 = win2.FindControl<TextBox>("InputPathBox")!;
                var convert2 = win2.FindControl<Button>("ConvertButton")!;
                var details2 = win2.FindControl<Button>("DetailsButton")!;
                var detailsTabs = win2.FindControl<TabControl>("DetailsTabs")!;
                var notesTab = win2.FindControl<TabItem>("NotesTab")!;

                input2.Text = xdfPath;
                Dispatcher.UIThread.RunJobs();

                convert2.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WaitUntil(() => details2.IsVisible);

                details2.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.True(detailsTabs.IsVisible);

                File.Delete(outKpPath);
                notesTab.Focus();
                Dispatcher.UIThread.RunJobs();
                win2.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();

                Assert.False(File.Exists(outKpPath));
                Assert.True(detailsTabs.IsVisible);
            }
            finally
            {
                win2.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task ErrorStatus_OpenFolderFailureAndRomBaseEditUpdateStatusCleanly()
    {
        string outDir = Path.Combine(_tempDir, "vanishing_out");
        Directory.CreateDirectory(outDir);
        string xdfPath = Path.Combine(_tempDir, "sample.xdf");
        string outKpPath = Path.Combine(outDir, "sample.kp");
        WriteSampleXdfWithSkipped(xdfPath);

        string a2lPath = Path.Combine(_tempDir, "sample.a2l");
        File.WriteAllText(a2lPath, "ASAP2_VERSION 1 61\n");

        await _session.Dispatch(() =>
        {
            var win = new MainWindow();
            try
            {
                win.Show();
                Dispatcher.UIThread.RunJobs();

                var inputBox = win.FindControl<TextBox>("InputPathBox")!;
                var outputBox = win.FindControl<TextBox>("OutputPathBox")!;
                var convertBtn = win.FindControl<Button>("ConvertButton")!;
                var openFolderBtn = win.FindControl<Button>("OpenFolderButton")!;
                var statusLabel = win.FindControl<TextBlock>("StatusLabel")!;
                var feedbackLabel = win.FindControl<TextBlock>("FeedbackDetailLabel")!;
                var romBaseBox = win.FindControl<TextBox>("RomBaseOverrideBox")!;
                var strictCheck = win.FindControl<CheckBox>("StrictEpkCheck")!;

                // 1. OpenFolder error must replace stale "Saved ..." status text.
                inputBox.Text = xdfPath;
                Dispatcher.UIThread.RunJobs();
                outputBox.Text = outKpPath;
                Dispatcher.UIThread.RunJobs();

                convertBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WaitUntil(() => openFolderBtn.IsVisible);
                Assert.True(File.Exists(outKpPath));

                Directory.Delete(outDir, recursive: true);
                openFolderBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                Assert.Equal("Could not open output folder.", statusLabel.Text);
                Assert.True(feedbackLabel.IsVisible);

                // 2. Editing RomBaseOverrideBox or toggling StrictEpkCheck clears stale validation error.
                inputBox.Text = a2lPath;
                Dispatcher.UIThread.RunJobs();
                romBaseBox.Text = "NOT_HEX";
                Dispatcher.UIThread.RunJobs();

                convertBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("Conversion failed.", statusLabel.Text);
                Assert.True(feedbackLabel.IsVisible);

                romBaseBox.Text = "0x80000000";
                Dispatcher.UIThread.RunJobs();
                Assert.NotEqual("Conversion failed.", statusLabel.Text);
                Assert.False(feedbackLabel.IsVisible);

                romBaseBox.Text = "BAD_HEX";
                Dispatcher.UIThread.RunJobs();
                convertBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.True(feedbackLabel.IsVisible);

                strictCheck.IsChecked = true;
                Dispatcher.UIThread.RunJobs();
                Assert.NotEqual("Conversion failed.", statusLabel.Text);
                Assert.False(feedbackLabel.IsVisible);
            }
            finally
            {
                win.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task FilePicker_HandlesExceptionsBlocksDoubleOpenAndIgnoresLateResultWhileRunning()
    {
        string pickedFile = Path.Combine(_tempDir, "picked.kp");
        File.WriteAllBytes(pickedFile, [0x0B, 0x00, 0x00, 0x00, .. "WinOLS File\0"u8]);

        await _session.Dispatch(() =>
        {
            var picker = new FakeFilePicker();
            var win = new MainWindow(startupArgs: null, filePicker: picker);
            try
            {
                win.Show();
                Dispatcher.UIThread.RunJobs();

                var browseBtn = win.FindControl<Button>("BrowseInputButton")!;
                var inputBox = win.FindControl<TextBox>("InputPathBox")!;
                var statusLabel = win.FindControl<TextBlock>("StatusLabel")!;
                var feedbackLabel = win.FindControl<TextBlock>("FeedbackDetailLabel")!;

                // 1. Picker exception is caught and surfaced cleanly in the UI.
                picker.OnPickInput = () => Task.FromException<string?>(new IOException("Portal unavailable"));
                browseBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                Assert.Equal("File dialog failed.", statusLabel.Text);
                Assert.True(feedbackLabel.IsVisible);
                Assert.Contains("Portal unavailable", feedbackLabel.Text);

                // 2. Rapid double-click does not open two concurrent pickers.
                int openCalls = 0;
                var tcs = new TaskCompletionSource<string?>();
                picker.OnPickInput = () =>
                {
                    openCalls++;
                    return tcs.Task;
                };

                browseBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                browseBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, openCalls);

                // 3. Resolving the picker while a conversion is running does not overwrite InputPath.
                object state = typeof(MainWindow).GetField("_state", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(win)!;
                state.GetType().GetMethod("SetBusy")!.Invoke(state, [true, "Converting..."]);
                try
                {
                    tcs.SetResult(pickedFile);
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(string.Empty, inputBox.Text ?? string.Empty);
                }
                finally
                {
                    state.GetType().GetMethod("SetBusy")!.Invoke(state, [false, "Ready"]);
                }
            }
            finally
            {
                win.Close();
            }
        }, CancellationToken.None);
    }

    private static void WaitUntil(Func<bool> predicate, int timeoutMs = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!predicate() && sw.ElapsedMilliseconds < timeoutMs)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(15);
        }
    }

    private static void WriteSampleXdfWithSkipped(string path)
    {
        File.WriteAllText(path, """
            <XDFFORMAT version="1.80">
              <XDFHEADER>
                <REGION type="0xFFFFFFFF" startaddress="0x0" size="0x1000" regionflags="0x0" name="Binary File" desc="Base" />
              </XDFHEADER>
              <XDFTABLE uniqueid="0x1">
                <title>GoodTable</title>
                <XDFAXIS id="x"><indexcount>2</indexcount><EMBEDDEDDATA mmedelementsizebits="8" mmedcolcount="2" /><LABEL index="0" value="0" /><LABEL index="1" value="1" /></XDFAXIS>
                <XDFAXIS id="y"><indexcount>1</indexcount><EMBEDDEDDATA mmedelementsizebits="8" mmedrowcount="1" /><LABEL index="0" value="0" /></XDFAXIS>
                <XDFAXIS id="z"><EMBEDDEDDATA mmedaddress="0x10" mmedelementsizebits="8" mmedrowcount="1" mmedcolcount="2" /></XDFAXIS>
              </XDFTABLE>
              <XDFTABLE uniqueid="0x2">
                <title>BadTable</title>
                <XDFAXIS id="x"><indexcount>0</indexcount></XDFAXIS>
                <XDFAXIS id="y"><indexcount>0</indexcount></XDFAXIS>
                <XDFAXIS id="z"><EMBEDDEDDATA mmedaddress="0x20" mmedelementsizebits="8" /></XDFAXIS>
              </XDFTABLE>
            </XDFFORMAT>
            """);
    }

    private sealed class FakeFilePicker : IFilePicker
    {
        public Func<Task<string?>>? OnPickInput { get; set; }
        public Func<Task<string?>>? OnPickBin { get; set; }
        public Func<Task<string?>>? OnPickOutput { get; set; }

        public Task<string?> PickInputFileAsync(Window owner, string currentInputPath) =>
            OnPickInput is not null ? OnPickInput() : Task.FromResult<string?>(null);

        public Task<string?> PickBinFileAsync(Window owner, string currentBinPath, string currentInputPath) =>
            OnPickBin is not null ? OnPickBin() : Task.FromResult<string?>(null);

        public Task<string?> PickOutputFileAsync(Window owner, OutputFormat targetFormat, string currentOutputPath) =>
            OnPickOutput is not null ? OnPickOutput() : Task.FromResult<string?>(null);
    }
}
