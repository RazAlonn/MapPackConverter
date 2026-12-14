using System.Text;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using MapPackCore;

namespace MapPackConverter.App;

internal interface IFilePicker
{
    Task<string?> PickInputFileAsync(Window owner, string currentInputPath);
    Task<string?> PickBinFileAsync(Window owner, string currentBinPath, string currentInputPath);
    Task<string?> PickOutputFileAsync(Window owner, OutputFormat targetFormat, string currentOutputPath);
}

/// <summary>Native open/save file pickers via Avalonia's IStorageProvider.</summary>
internal sealed class FileDialogs : IFilePicker
{
    public static FileDialogs Default { get; } = new();

    private static readonly FilePickerFileType MapPacksFilter = new("Map Packs (*.a2l;*.kp;*.xdf)")
    {
        Patterns = ["*.a2l", "*.A2L", "*.kp", "*.KP", "*.xdf", "*.XDF"],
    };

    private static readonly FilePickerFileType A2lFilter = new("ASAM A2L (*.a2l)")
    {
        Patterns = ["*.a2l", "*.A2L"],
    };

    private static readonly FilePickerFileType KpFilter = new("WinOLS KP (*.kp)")
    {
        Patterns = ["*.kp", "*.KP"],
    };

    private static readonly FilePickerFileType XdfFilter = new("TunerPro XDF (*.xdf)")
    {
        Patterns = ["*.xdf", "*.XDF"],
    };

    private static readonly FilePickerFileType BinFilter = new("ECU BIN Files (*.bin;*.ori)")
    {
        Patterns = ["*.bin", "*.BIN", "*.ori", "*.ORI"],
    };

    public async Task<string?> PickInputFileAsync(Window owner, string currentInputPath)
    {
        IStorageFolder? startFolder = await TryResolveStartFolderAsync(
            owner.StorageProvider,
            ConversionUiRules.TryResolveInitialDirectory(currentInputPath));

        IReadOnlyList<IStorageFile> files = await owner.StorageProvider.OpenFilePickerAsync(
            BuildInputOpenOptions(startFolder));

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickBinFileAsync(Window owner, string currentBinPath, string currentInputPath)
    {
        string? initialDir = ConversionUiRules.TryResolveInitialDirectory(currentBinPath)
            ?? ConversionUiRules.TryResolveInitialDirectory(currentInputPath);
        IStorageFolder? startFolder = await TryResolveStartFolderAsync(owner.StorageProvider, initialDir);

        IReadOnlyList<IStorageFile> files = await owner.StorageProvider.OpenFilePickerAsync(
            BuildBinOpenOptions(startFolder));

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickOutputFileAsync(Window owner, OutputFormat targetFormat, string currentOutputPath)
    {
        string current = currentOutputPath.Trim();
        IStorageFolder? startFolder = !string.IsNullOrEmpty(current)
            ? await TryResolveStartFolderAsync(owner.StorageProvider, ConversionUiRules.TryResolveInitialDirectory(current))
            : null;

        IStorageFile? file = await owner.StorageProvider.SaveFilePickerAsync(
            BuildOutputSaveOptions(targetFormat, current, startFolder));

        return file?.TryGetLocalPath();
    }

    internal static FilePickerOpenOptions BuildInputOpenOptions(IStorageFolder? startFolder) => new()
    {
        Title = "Select Input Map Pack",
        AllowMultiple = false,
        SuggestedStartLocation = ValidateStartFolder(startFolder),
        FileTypeFilter = [MapPacksFilter, A2lFilter, KpFilter, XdfFilter, FilePickerFileTypes.All],
    };

    internal static FilePickerOpenOptions BuildBinOpenOptions(IStorageFolder? startFolder) => new()
    {
        Title = "Select ECU BIN File",
        AllowMultiple = false,
        SuggestedStartLocation = ValidateStartFolder(startFolder),
        FileTypeFilter = [BinFilter, FilePickerFileTypes.All],
    };

    internal static FilePickerSaveOptions BuildOutputSaveOptions(
        OutputFormat targetFormat,
        string currentOutputPath,
        IStorageFolder? startFolder)
    {
        bool isKp = targetFormat == OutputFormat.Kp292;
        string current = currentOutputPath.Trim();

        return new FilePickerSaveOptions
        {
            Title = "Save Converted Map Pack As",
            DefaultExtension = isKp ? "kp" : "xdf",
            SuggestedFileName = !string.IsNullOrEmpty(current) ? Path.GetFileName(current) : null,
            SuggestedStartLocation = ValidateStartFolder(startFolder),
            ShowOverwritePrompt = true,
            FileTypeChoices = [isKp ? KpFilter : XdfFilter, FilePickerFileTypes.All],
        };
    }

    // Avalonia's BclStorageFolder returns a relative Path URI for filesystem roots (e.g. "/" or "C:\"),
    // which causes Avalonia.Native on macOS to throw InvalidOperationException when reading Path.AbsoluteUri.
    internal static IStorageFolder? ValidateStartFolder(IStorageFolder? folder) =>
        folder?.Path.IsAbsoluteUri == true ? folder : null;

    internal static Uri? TryBuildDirectoryUri(string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
            return null;

        // Preserve trailing spaces in legitimate directory names (e.g. "/tmp/ECU maps "), stripping only line endings.
        string stripped = StripWin32DevicePrefix(directoryPath.Trim('\r', '\n'));
        if (string.IsNullOrWhiteSpace(stripped))
            return null;

        // Reject unhandled Win32 device namespace paths (e.g. \\?\Volume{GUID}\ or \\?\GLOBALROOT\).
        if (stripped.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            stripped.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            // UNC path: \\server\share\dir -> file://server/share/dir
            if (stripped.StartsWith(@"\\", StringComparison.Ordinal))
            {
                string[] parts = stripped[2..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0)
                    return null;

                var sb = new StringBuilder("file://");
                sb.Append(parts[0]);
                for (int i = 1; i < parts.Length; i++)
                {
                    sb.Append('/');
                    sb.Append(Uri.EscapeDataString(parts[i]));
                }

                return new Uri(sb.ToString(), UriKind.Absolute);
            }

            // Windows drive path: C:\dir\ecu%50 -> file:///C:/dir/ecu%2550
            if (stripped.Length >= 2 && char.IsAsciiLetter(stripped[0]) && stripped[1] == ':')
            {
                string drive = stripped[..2];
                string rest = stripped.Length > 2 ? stripped[2..] : string.Empty;
                string[] parts = rest.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);

                var sb = new StringBuilder("file:///");
                sb.Append(drive);
                if (parts.Length == 0)
                {
                    sb.Append('/');
                }
                else
                {
                    foreach (string part in parts)
                    {
                        sb.Append('/');
                        sb.Append(Uri.EscapeDataString(part));
                    }
                }

                return new Uri(sb.ToString(), UriKind.Absolute);
            }

            // Unix absolute path: /home/user/ECU #1 -> file:///home/user/ECU%20%231
            if (stripped[0] == '/')
            {
                string[] parts = stripped.Split('/', StringSplitOptions.RemoveEmptyEntries);
                var sb = new StringBuilder("file:///");
                for (int i = 0; i < parts.Length; i++)
                {
                    if (i > 0)
                        sb.Append('/');
                    sb.Append(Uri.EscapeDataString(parts[i]));
                }

                return new Uri(sb.ToString(), UriKind.Absolute);
            }

            return null;
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    private static async Task<IStorageFolder?> TryResolveStartFolderAsync(
        IStorageProvider storageProvider,
        string? directoryPath)
    {
        if (TryBuildDirectoryUri(directoryPath) is not { } uri)
            return null;

        try
        {
            return ValidateStartFolder(await storageProvider.TryGetFolderFromPathAsync(uri));
        }
        catch
        {
            return null;
        }
    }

    private static string StripWin32DevicePrefix(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(@"\\.\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path[8..];
        }

        if ((path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
             path.StartsWith(@"\\.\", StringComparison.Ordinal)) &&
            path.Length >= 6 &&
            char.IsAsciiLetter(path[4]) &&
            path[5] == ':')
        {
            return path[4..];
        }

        return path;
    }
}
