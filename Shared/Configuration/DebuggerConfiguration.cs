namespace Shared.Configuration;

/// <summary>
/// Configuration for CDB debugger and symbol handling in DumpAnalysisService.
/// These are server-side defaults that can be overridden by per-request SymbolsConfiguration.
/// </summary>
public class DebuggerConfiguration
{
    /// <summary>
    /// Default symbol cache directory path.
    /// If not specified, uses: %LOCALAPPDATA%\DumpAnalysisService\symbols
    /// </summary>
    public string? DefaultSymbolCache { get; set; }

    /// <summary>
    /// Gets or sets an optional additional path to be appended to the default symbol path.
    /// </summary>
    /// <remarks>This property allows customization of the default symbol path by appending an extra path
    /// segment.  It can be useful for including additional directories where symbols are stored.</remarks>
    public string? DefaultSymbolPathExtra { get; set; }

    /// <summary>
    /// Default Microsoft symbol servers (semicolon-separated).
    /// If not specified, uses standard Microsoft symbol servers.
    /// </summary>
    public string? DefaultSymbolServers { get; set; }

    /// <summary>
    /// Names of extra environment variables cdb.exe inherits from the service, on top of the
    /// built-in minimal set (system paths, temp and profile directories, processor information).
    /// Example: _NT_SYMBOL_PROXY for symbol downloads through a proxy.
    /// </summary>
    public List<string> CdbEnvironmentVariables { get; set; } = [];

    /// <summary>
    /// Runs each cdb.exe in a Windows job object that allows no child processes.
    /// The job always ends cdb.exe when the service exits; set false only if an extension
    /// you rely on has to start processes.
    /// </summary>
    public bool RestrictCdbChildProcesses { get; set; } = true;

    /// <summary>
    /// Sessions without a load, command or analysis for this long are closed. Zero turns it off.
    /// </summary>
    public TimeSpan SessionIdleTimeout { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Upper bound of one command's output in UTF-8 bytes (default 256 KB); longer output is cut
    /// off with an "[output truncated: N bytes omitted]" note. 0 or less: unbounded.
    /// </summary>
    public int MaxCommandOutputBytes { get; set; } = 256 * 1024;

    /// <summary>
    /// Symbol locations tool arguments (load_dump, set_symbols) may name besides local directories
    /// and https servers: prefixes such as "\\\\symbols\\share" or "http://symbols.internal/".
    /// </summary>
    public List<string> AllowedSymbolLocations { get; set; } = [];

    /// <summary>
    /// Gets the effective symbol cache path, using environment fallback if needed.
    /// </summary>
    public string GetSymbolCachePath()
    {
        if (!string.IsNullOrWhiteSpace(DefaultSymbolCache))
            return DefaultSymbolCache;

        // Fallback to default location
        return ApplicationPaths.GetSymbolsDirectory();
    }

    /// <summary>
    /// Gets the list of default symbol servers, split by semicolon.
    /// Returns hardcoded Microsoft servers if not configured.
    /// </summary>
    public string[] GetDefaultSymbolServers()
    {
        if (!string.IsNullOrWhiteSpace(DefaultSymbolServers))
        {
            return DefaultSymbolServers
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .ToArray();
        }

        // Fallback to Microsoft default servers
        return new[]
        {
            "srv*https://msdl.microsoft.com/download/symbols",
            "srv*https://symbols.nuget.org/download/symbols",
            "srv*https://download.microsoft.com/download/symbols"
        };
    }
}
