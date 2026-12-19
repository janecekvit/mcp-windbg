namespace DumpAnalysisService.Security;

/// <summary>
/// Enforces Security:AllowedDumpDirectories for every operation that opens a dump file. Check it
/// before anything else touches the path: the decision itself never accesses the dump's location.
/// </summary>
public static class DumpPathPolicy
{
    /// <summary>
    /// Throws <see cref="UnauthorizedAccessException"/> when the dump lies outside the
    /// configured directories. An empty list allows any path the service can read.
    /// </summary>
    public static void EnsureAllowed(string dumpFilePath, SecurityOptions options)
    {
        if (!IsAllowed(dumpFilePath, options))
            throw new UnauthorizedAccessException("Dump file is outside the directories allowed by Security:AllowedDumpDirectories");
    }

    /// <summary>
    /// True when the dump lies inside a configured directory, or none is configured. The path is
    /// compared as written; only a configured directory may also match by its long name.
    /// </summary>
    public static bool IsAllowed(string dumpFilePath, SecurityOptions options)
    {
        var allowedDirectories = options.AllowedDumpDirectories;
        if (allowedDirectories.Count == 0)
            return true;

        var fullPath = _FullPathAsWritten(dumpFilePath);
        return allowedDirectories
            .Where(directory => !string.IsNullOrWhiteSpace(directory))
            .Any(directory => _IsInside(fullPath, _FullPathAsWritten(directory)) || _IsInside(fullPath, Path.GetFullPath(directory)));
    }

    private static bool _IsInside(string fullPath, string directory) =>
        fullPath.StartsWith(Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The full path without a file system lookup. On Windows, Path.GetFullPath asks the file system
    /// (or the remote host) for the long name of a path with a "~", so the "~" is hidden from it
    /// behind a control character, which no Windows file name can hold.
    /// </summary>
    private static string _FullPathAsWritten(string path)
    {
        const char tilde = '~';
        const char placeholder = '\u0001';
        return OperatingSystem.IsWindows()
            ? Path.GetFullPath(path.Replace(tilde, placeholder)).Replace(placeholder, tilde)
            : Path.GetFullPath(path);
    }
}
