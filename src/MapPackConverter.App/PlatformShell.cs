using System.Diagnostics;

namespace MapPackConverter.App;

/// <summary>Cross-platform OS helpers for revealing output files in the native file manager.</summary>
internal static class PlatformShell
{
    public static void OpenContainingFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        string fullPath = Path.GetFullPath(path.Trim());
        bool fileExists = File.Exists(fullPath);
        string? dir = Directory.Exists(fullPath) ? fullPath : Path.GetDirectoryName(fullPath);
        bool dirExists = !string.IsNullOrEmpty(dir) && Directory.Exists(dir);

        ProcessStartInfo psi = BuildOpenCommand(
            fullPath,
            dir,
            fileExists,
            dirExists,
            OperatingSystem.IsWindows(),
            OperatingSystem.IsMacOS());

        using Process? _ = Process.Start(psi);
    }

    internal static ProcessStartInfo BuildOpenCommand(
        string fullPath,
        string? containingDir,
        bool fileExists,
        bool dirExists,
        bool isWindows,
        bool isMacOS)
    {
        if (isWindows)
        {
            if (fileExists)
            {
                return new ProcessStartInfo("explorer.exe", $"/select,\"{fullPath}\"")
                {
                    UseShellExecute = true,
                };
            }

            if (dirExists && !string.IsNullOrEmpty(containingDir))
            {
                return new ProcessStartInfo("explorer.exe", $"\"{containingDir}\"")
                {
                    UseShellExecute = true,
                };
            }

            throw new DirectoryNotFoundException($"The output folder no longer exists: {containingDir ?? fullPath}");
        }

        if (isMacOS)
        {
            if (fileExists)
            {
                var psi = new ProcessStartInfo("open") { UseShellExecute = false };
                psi.ArgumentList.Add("-R");
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add(fullPath);
                return psi;
            }

            if (dirExists && !string.IsNullOrEmpty(containingDir))
            {
                var psi = new ProcessStartInfo("open") { UseShellExecute = false };
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add(containingDir);
                return psi;
            }

            throw new DirectoryNotFoundException($"The output folder no longer exists: {containingDir ?? fullPath}");
        }

        if (dirExists && !string.IsNullOrEmpty(containingDir))
        {
            var psi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            psi.ArgumentList.Add(containingDir);
            return psi;
        }

        throw new DirectoryNotFoundException($"The output folder no longer exists: {containingDir ?? fullPath}");
    }
}
