using System.IO.Enumeration;
using System.Reflection;
using Avalonia.Platform.Storage;
using MapPackConverter.App;
using MapPackCore;

namespace MapPackConverter.App.Tests;

public sealed class PlatformAndHelpersTests
{
    [Fact]
    public void TryBuildDirectoryUri_HandlesExtendedLengthPercentAndSpecialChars()
    {
        Uri? extUri = FileDialogs.TryBuildDirectoryUri(@"\\?\C:\maps\ecu%50_v1");
        Assert.NotNull(extUri);
        Assert.Equal(@"C:\maps\ecu%50_v1", extUri!.LocalPath);

        Uri? uncUri = FileDialogs.TryBuildDirectoryUri(@"\\?\UNC\server\share\ECU #1\sub%41");
        Assert.NotNull(uncUri);
        Assert.Equal(@"\\server\share\ECU #1\sub%41", uncUri!.LocalPath);

        Uri? unixUri = FileDialogs.TryBuildDirectoryUri("/home/user/ECU #1/v?2/ecu%50");
        Assert.NotNull(unixUri);
        Assert.Equal("/home/user/ECU #1/v?2/ecu%50", unixUri!.LocalPath);
        Assert.Empty(unixUri.Fragment);
        Assert.Empty(unixUri.Query);

        Assert.Null(FileDialogs.TryBuildDirectoryUri("   "));
        Assert.Null(FileDialogs.TryBuildDirectoryUri("relative/dir"));
    }

    [Fact]
    public void TryBuildDirectoryUri_RejectsWin32DevicePathsAndPreservesTrailingSpaces()
    {
        // Unhandled Win32 device namespace paths must return null instead of misparsing "?" as a URI query.
        Assert.Null(FileDialogs.TryBuildDirectoryUri(@"\\?\Volume{467ff2af-43aa-46fc-93f7-3a585e66c025}\Windows"));
        Assert.Null(FileDialogs.TryBuildDirectoryUri(@"\\?\GLOBALROOT\Device\HarddiskVolume1\maps"));
        Assert.Null(FileDialogs.TryBuildDirectoryUri(@"\\.\PhysicalDrive0\maps"));

        // Legitimate trailing spaces in POSIX directory names must be preserved and percent-encoded.
        Uri? spacedUnix = FileDialogs.TryBuildDirectoryUri("/tmp/ECU maps ");
        Assert.NotNull(spacedUnix);
        Assert.Equal("file:///tmp/ECU%20maps%20", spacedUnix!.AbsoluteUri);
        Assert.Equal("/tmp/ECU maps ", spacedUnix.LocalPath);
    }

    [Fact]
    public void ValidateStartFolder_RejectsRootFolderWithRelativeUriAndAcceptsSubdirectory()
    {
        Type bclFolderType = typeof(IStorageProvider).Assembly.GetType(
            "Avalonia.Platform.Storage.FileIO.BclStorageFolder",
            throwOnError: true)!;

        string rootPath = Path.GetPathRoot(Path.GetTempPath())!;
        var rootFolder = (IStorageFolder)Activator.CreateInstance(bclFolderType, [new DirectoryInfo(rootPath)])!;
        Assert.False(rootFolder.Path.IsAbsoluteUri);
        Assert.Null(FileDialogs.ValidateStartFolder(rootFolder));

        var tempFolder = (IStorageFolder)Activator.CreateInstance(bclFolderType, [new DirectoryInfo(Path.GetTempPath())])!;
        Assert.True(tempFolder.Path.IsAbsoluteUri);
        Assert.Same(tempFolder, FileDialogs.ValidateStartFolder(tempFolder));
        Assert.Null(FileDialogs.ValidateStartFolder(null));
    }

    [Fact]
    public void FilePickerOptions_MatchUppercaseCaseSensitivelyAndEnableOverwritePrompt()
    {
        FilePickerOpenOptions inputOptions = FileDialogs.BuildInputOpenOptions(startFolder: null);
        IReadOnlyList<string> mapPatterns = inputOptions.FileTypeFilter![0].Patterns!;
        Assert.Contains(mapPatterns, p => FileSystemName.MatchesSimpleExpression(p, "ecu.a2l", ignoreCase: false));
        Assert.Contains(mapPatterns, p => FileSystemName.MatchesSimpleExpression(p, "ECU.A2L", ignoreCase: false));
        Assert.Contains(mapPatterns, p => FileSystemName.MatchesSimpleExpression(p, "ECU.KP", ignoreCase: false));
        Assert.Contains(mapPatterns, p => FileSystemName.MatchesSimpleExpression(p, "ECU.XDF", ignoreCase: false));

        FilePickerOpenOptions binOptions = FileDialogs.BuildBinOpenOptions(startFolder: null);
        IReadOnlyList<string> binPatterns = binOptions.FileTypeFilter![0].Patterns!;
        Assert.Contains(binPatterns, p => FileSystemName.MatchesSimpleExpression(p, "flash.bin", ignoreCase: false));
        Assert.Contains(binPatterns, p => FileSystemName.MatchesSimpleExpression(p, "FLASH.BIN", ignoreCase: false));
        Assert.Contains(binPatterns, p => FileSystemName.MatchesSimpleExpression(p, "ORIG.ORI", ignoreCase: false));

        FilePickerSaveOptions kpSave = FileDialogs.BuildOutputSaveOptions(OutputFormat.Kp292, "tune.kp", startFolder: null);
        Assert.True(kpSave.ShowOverwritePrompt);
        Assert.Equal("kp", kpSave.DefaultExtension);
        Assert.Contains(kpSave.FileTypeChoices![0].Patterns!, p => FileSystemName.MatchesSimpleExpression(p, "TUNE.KP", ignoreCase: false));

        FilePickerSaveOptions xdfSave = FileDialogs.BuildOutputSaveOptions(OutputFormat.Xdf, "tune.xdf", startFolder: null);
        Assert.True(xdfSave.ShowOverwritePrompt);
        Assert.Equal("xdf", xdfSave.DefaultExtension);
        Assert.Contains(xdfSave.FileTypeChoices![0].Patterns!, p => FileSystemName.MatchesSimpleExpression(p, "TUNE.XDF", ignoreCase: false));
    }

    [Fact]
    public void PlatformShell_BuildOpenCommand_MatchesOsAndThrowsWhenMissing()
    {
        var winFile = PlatformShell.BuildOpenCommand(@"C:\out\map.xdf", @"C:\out", fileExists: true, dirExists: true, isWindows: true, isMacOS: false);
        Assert.Equal("explorer.exe", winFile.FileName);
        Assert.Equal("/select,\"C:\\out\\map.xdf\"", winFile.Arguments);

        var macFile = PlatformShell.BuildOpenCommand("/tmp/-odd.xdf", "/tmp", fileExists: true, dirExists: true, isWindows: false, isMacOS: true);
        Assert.Equal("open", macFile.FileName);
        Assert.Equal(["-R", "--", "/tmp/-odd.xdf"], macFile.ArgumentList);

        var macDir = PlatformShell.BuildOpenCommand("/tmp/missing.xdf", "/tmp", fileExists: false, dirExists: true, isWindows: false, isMacOS: true);
        Assert.Equal(["--", "/tmp"], macDir.ArgumentList);

        var linuxDir = PlatformShell.BuildOpenCommand("/tmp/map.xdf", "/tmp", fileExists: true, dirExists: true, isWindows: false, isMacOS: false);
        Assert.Equal("xdg-open", linuxDir.FileName);
        Assert.Equal(["/tmp"], linuxDir.ArgumentList);

        Assert.Throws<DirectoryNotFoundException>(() =>
            PlatformShell.BuildOpenCommand("/nonexistent/map.xdf", "/nonexistent", fileExists: false, dirExists: false, isWindows: false, isMacOS: false));
    }
}
