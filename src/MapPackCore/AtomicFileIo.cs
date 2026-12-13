using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32.SafeHandles;

namespace MapPackCore;

/// <summary>Path-collision checks (with canonical/symlink resolution) and atomic temp-file writes.</summary>
internal static class AtomicFileIo
{
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint FileShareDelete = 0x00000004;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint VolumeNameDos = 0x0;

    public static bool TryCheckOutputCollisions(
        IReadOnlyList<(string Label, string Path)> outputs,
        IReadOnlyList<string> inputs,
        [NotNullWhen(false)] out string? error)
    {
        try
        {
            string[] outputKeys = new string[outputs.Count];
            for (int i = 0; i < outputs.Count; i++)
            {
                (string label, string rawPath) = outputs[i];
                if (EndsWithDirectorySeparator(rawPath))
                {
                    error = $"{label} path '{rawPath}' is a directory; specify a file path.";
                    return false;
                }

                string full = NormalizeFullPath(rawPath);
                if (EndsWithDirectorySeparator(full) ||
                    string.IsNullOrEmpty(Path.GetFileName(full)) ||
                    Directory.Exists(full))
                {
                    error = $"{label} path '{rawPath}' is a directory; specify a file path.";
                    return false;
                }

                string resolved = ResolveCanonicalPath(rawPath);
                if (Directory.Exists(resolved))
                {
                    error = $"{label} path '{rawPath}' is a directory; specify a file path.";
                    return false;
                }

                outputKeys[i] = ToCanonicalKey(resolved);
            }

            string[] inputKeys = new string[inputs.Count];
            for (int i = 0; i < inputs.Count; i++)
                inputKeys[i] = ToCanonicalKey(ResolveCanonicalPath(inputs[i]));

            for (int i = 0; i < outputs.Count; i++)
            {
                for (int k = 0; k < inputKeys.Length; k++)
                {
                    if (string.Equals(outputKeys[i], inputKeys[k], StringComparison.Ordinal))
                    {
                        error = $"{outputs[i].Label} '{outputs[i].Path}' is an input file; choose another output path.";
                        return false;
                    }
                }

                for (int j = 0; j < i; j++)
                {
                    if (string.Equals(outputKeys[i], outputKeys[j], StringComparison.Ordinal))
                    {
                        error = $"'{outputs[i].Path}' is specified for two outputs; choose distinct output paths.";
                        return false;
                    }

                    if (IsAncestorPath(outputKeys[j], outputKeys[i]) ||
                        IsAncestorPath(outputKeys[i], outputKeys[j]))
                    {
                        error = $"{outputs[i].Label} path '{outputs[i].Path}' conflicts with {outputs[j].Label.ToLowerInvariant()} path '{outputs[j].Path}'; choose distinct file paths.";
                        return false;
                    }
                }
            }

            error = null;
            return true;
        }
        catch (Exception ex) when (IsFileSystemException(ex))
        {
            error = $"Invalid file path: {ex.Message}";
            return false;
        }
    }

    public static StagedWrite StageWrite(string destinationPath, ReadOnlySpan<byte> bytes)
    {
        if (string.IsNullOrWhiteSpace(destinationPath) || EndsWithDirectorySeparator(destinationPath))
            throw new IOException($"Destination path '{destinationPath}' is a directory; specify a file path.");

        string fullDest = Path.GetFullPath(destinationPath);
        if (EndsWithDirectorySeparator(fullDest) ||
            string.IsNullOrEmpty(Path.GetFileName(fullDest)) ||
            Directory.Exists(fullDest))
        {
            throw new IOException($"Destination path '{destinationPath}' is a directory; specify a file path.");
        }

        string? dir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        // Keep temp filenames short (37 chars) so valid 219-255 char target names stay under the 255-char filename limit.
        string tempDir = string.IsNullOrEmpty(dir) ? "." : dir;
        string tempPath = Path.Combine(tempDir, $".{Guid.NewGuid():N}.tmp");

        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes);
                fs.Flush(flushToDisk: true);
            }

            return new StagedWrite(tempPath, fullDest);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    public static void WriteAllBytesAtomic(string destinationPath, ReadOnlySpan<byte> bytes)
    {
        using StagedWrite staged = StageWrite(destinationPath, bytes);
        staged.Commit();
    }

    public static bool IsFileSystemException(Exception ex) =>
        ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or SecurityException;

    public sealed class StagedWrite : IDisposable
    {
        private readonly string _tempPath;
        private readonly string _fullDest;
        private bool _committed;

        internal StagedWrite(string tempPath, string fullDest)
        {
            _tempPath = tempPath;
            _fullDest = fullDest;
        }

        public void Commit()
        {
            if (_committed)
                return;

            // On Windows, concurrent MoveFileExW replacements on the same target can transiently fail with
            // sharing or access-denied errors; retry briefly before propagating.
            const int maxMoveAttempts = 8;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(_tempPath, _fullDest, overwrite: true);
                    _committed = true;
                    return;
                }
                catch (Exception ex) when (attempt < maxMoveAttempts &&
                                           (ex is IOException or UnauthorizedAccessException))
                {
                    Thread.Sleep(attempt * 5);
                }
            }
        }

        public void Dispose()
        {
            if (!_committed)
                TryDeleteFile(_tempPath);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup of temp file.
        }
    }

    private static bool EndsWithDirectorySeparator(string path) =>
        path.Length > 0 &&
        (path[^1] == Path.DirectorySeparatorChar || path[^1] == Path.AltDirectorySeparatorChar);

    private static bool IsAncestorPath(string ancestor, string descendant)
    {
        if (ancestor.Length == 0 || descendant.Length <= ancestor.Length)
            return false;

        if (!descendant.StartsWith(ancestor, StringComparison.Ordinal))
            return false;

        if (ancestor[^1] == Path.DirectorySeparatorChar || ancestor[^1] == Path.AltDirectorySeparatorChar)
            return true;

        char next = descendant[ancestor.Length];
        return next == Path.DirectorySeparatorChar || next == Path.AltDirectorySeparatorChar;
    }

    private static string ToCanonicalKey(string resolvedPath) =>
        OperatingSystem.IsWindows() ? resolvedPath.ToUpperInvariant() : resolvedPath;

    private static string ResolveCanonicalPath(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            string full = NormalizeFullPath(path);
            return ResolveWindowsPath(full);
        }

        return ResolveUnixPath(path);
    }

    private static string NormalizeFullPath(string path)
    {
        string full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows())
        {
            if (full.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
                full.StartsWith(@"\\.\UNC\", StringComparison.OrdinalIgnoreCase))
            {
                full = Path.GetFullPath(@"\\" + full[8..]);
            }
            else if ((full.StartsWith(@"\\?\", StringComparison.Ordinal) ||
                      full.StartsWith(@"\\.\", StringComparison.Ordinal)) &&
                     full.Length >= 6 &&
                     char.IsAsciiLetter(full[4]) &&
                     full[5] == ':' &&
                     (full.Length == 6 || full[6] == '\\' || full[6] == '/'))
            {
                full = Path.GetFullPath(full[4..]);
            }
        }

        return full;
    }

    private static string ResolveWindowsPath(string full)
    {
        string current = Path.TrimEndingDirectorySeparator(full);
        var trailing = new Stack<string>();

        while (!string.IsNullOrEmpty(current))
        {
            if (TryGetFinalPathByHandle(current, out string? finalAncestor))
            {
                string resolved = NormalizeFullPath(finalAncestor);
                if (trailing.Count == 0)
                    return resolved;

                string firstCandidate = Path.Combine(resolved, trailing.Peek());
                while (trailing.Count > 0)
                    resolved = Path.Combine(resolved, trailing.Pop());

                // CreateFileW cannot open dangling symlinks; fall back to managed link resolution if needed.
                if (HasLinkTarget(firstCandidate))
                    return ResolveAllLinks(resolved);

                return resolved;
            }

            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal))
                break;

            string name = Path.GetFileName(current);
            if (!string.IsNullOrEmpty(name))
                trailing.Push(name);

            current = parent;
        }

        return ResolveAllLinks(full);
    }

    private static bool TryGetFinalPathByHandle(string path, [NotNullWhen(true)] out string? finalPath)
    {
        finalPath = null;
        string openPath = ToWin32OpenPath(path);

        using SafeFileHandle handle = CreateFileW(
            openPath,
            dwDesiredAccess: 0,
            dwShareMode: FileShareRead | FileShareWrite | FileShareDelete,
            lpSecurityAttributes: IntPtr.Zero,
            dwCreationDisposition: OpenExisting,
            dwFlagsAndAttributes: FileFlagBackupSemantics,
            hTemplateFile: IntPtr.Zero);

        if (handle.IsInvalid)
            return false;

        char[] buffer = new char[260];
        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, VolumeNameDos);
            if (length == 0)
                return false;

            if (length < (uint)buffer.Length)
            {
                finalPath = new string(buffer, 0, (int)length);
                return true;
            }

            if (length > 65536)
                return false;

            buffer = new char[length + 1];
        }

        return false;
    }

    private static string ToWin32OpenPath(string fullPath)
    {
        if (fullPath.Length < 260 ||
            fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            fullPath.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return fullPath;
        }

        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
            return string.Concat(@"\\?\UNC\", fullPath.AsSpan(2));

        return string.Concat(@"\\?\", fullPath);
    }

    private static bool HasLinkTarget(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget is not null;
        }
        catch
        {
            return false;
        }
    }

    private static string ResolveUnixPath(string path)
    {
        // Validate syntax via Path.GetFullPath without using its lexically-collapsed result.
        _ = Path.GetFullPath(path);

        string rooted = Path.IsPathRooted(path)
            ? path
            : Path.Combine(Directory.GetCurrentDirectory(), path);

        string? root = Path.GetPathRoot(rooted);
        if (string.IsNullOrEmpty(root))
            return Path.GetFullPath(path);

        var currentParts = new List<string>();
        var remaining = new Stack<string>();
        PushSegments(remaining, rooted[root.Length..]);

        int resolutions = 0;
        const int maxResolutions = 40;

        while (remaining.Count > 0)
        {
            string segment = remaining.Pop();
            if (segment == ".")
                continue;

            if (segment == "..")
            {
                if (currentParts.Count > 0)
                    currentParts.RemoveAt(currentParts.Count - 1);
                continue;
            }

            string candidate = BuildUnixPath(root, currentParts, segment);
            if (resolutions < maxResolutions && TryGetUnixLinkTarget(candidate, out string? linkTarget))
            {
                resolutions++;
                if (Path.IsPathRooted(linkTarget))
                {
                    string? targetRoot = Path.GetPathRoot(linkTarget);
                    if (!string.IsNullOrEmpty(targetRoot))
                    {
                        root = targetRoot;
                        currentParts.Clear();
                        PushSegments(remaining, linkTarget[targetRoot.Length..]);
                        continue;
                    }
                }
                else
                {
                    PushSegments(remaining, linkTarget);
                    continue;
                }
            }

            currentParts.Add(segment);
        }

        return BuildUnixPath(root, currentParts, trailingSegment: null);
    }

    private static string BuildUnixPath(string root, List<string> parts, string? trailingSegment)
    {
        if (parts.Count == 0)
            return trailingSegment is null ? root : root + trailingSegment;

        string joined = string.Join(Path.DirectorySeparatorChar, parts);
        return trailingSegment is null
            ? root + joined
            : string.Concat(root, joined, Path.DirectorySeparatorChar, trailingSegment);
    }

    private static bool TryGetUnixLinkTarget(string candidate, [NotNullWhen(true)] out string? linkTarget)
    {
        linkTarget = null;
        try
        {
            string? target = new FileInfo(candidate).LinkTarget;
            if (!string.IsNullOrEmpty(target))
            {
                linkTarget = target;
                return true;
            }
        }
        catch
        {
            // Fall back to the unresolved segment when link inspection is unavailable.
        }

        return false;
    }

    private static string ResolveAllLinks(string full)
    {
        StringComparison cmp = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        string? root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root))
            return full;

        var remaining = new Stack<string>();
        PushSegments(remaining, full[root.Length..]);

        string current = root;
        int resolutions = 0;
        const int maxResolutions = 32;

        while (remaining.Count > 0)
        {
            string segment = remaining.Pop();
            string candidate = Path.Combine(current, segment);

            if (resolutions < maxResolutions && TryResolveLink(candidate, out string? target))
            {
                string targetFull = NormalizeFullPath(target);
                if (!string.Equals(targetFull, candidate, cmp))
                {
                    string? targetRoot = Path.GetPathRoot(targetFull);
                    if (!string.IsNullOrEmpty(targetRoot))
                    {
                        resolutions++;
                        current = targetRoot;
                        PushSegments(remaining, targetFull[targetRoot.Length..]);
                        continue;
                    }
                }
            }

            current = candidate;
        }

        return current;
    }

    private static void PushSegments(Stack<string> stack, string relativePath)
    {
        string[] parts = relativePath.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        for (int i = parts.Length - 1; i >= 0; i--)
            stack.Push(parts[i]);
    }

    private static bool TryResolveLink(string candidate, [NotNullWhen(true)] out string? target)
    {
        target = null;
        try
        {
            FileSystemInfo? resolved = null;
            if (Directory.Exists(candidate))
            {
                resolved = new DirectoryInfo(candidate).ResolveLinkTarget(returnFinalTarget: true);
            }
            else if (File.Exists(candidate))
            {
                resolved = new FileInfo(candidate).ResolveLinkTarget(returnFinalTarget: true);
            }
            else
            {
                var fi = new FileInfo(candidate);
                if (fi.LinkTarget is not null)
                    resolved = fi.ResolveLinkTarget(returnFinalTarget: true);
            }

            if (resolved is not null)
            {
                target = resolved.FullName;
                return true;
            }
        }
        catch
        {
            // Fall back to the unresolved segment when link inspection is unavailable.
        }

        return false;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile,
        [Out] char[] lpszFilePath,
        uint cchFilePath,
        uint dwFlags);
}
