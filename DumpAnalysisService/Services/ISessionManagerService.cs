using Shared.Models;

namespace DumpAnalysisService.Services;

public interface ISessionManagerService : IDisposable
{
    /// <summary>
    /// Creates a new debugging session and loads the specified dump file with job-based progress reporting
    /// </summary>
    /// <param name="jobId">Job ID for progress tracking</param>
    /// <param name="dumpFilePath">Path to the memory dump file to load</param>
    /// <param name="symbols">Optional: Symbol configuration from MCP server</param>
    /// <param name="owner">Caller id that owns the session (null: unowned, visible to unrestricted callers only)</param>
    /// <param name="cancellationToken">Token to cancel the operation</param>
    /// <returns>Unique session ID for the created session</returns>
    Task<string> CreateSessionWithDumpAsync(
        string jobId,
        string dumpFilePath,
        Shared.Configuration.SymbolsConfiguration? symbols = null,
        string? owner = null,
        CancellationToken cancellationToken = default);

    /// <summary>The caller id that owns the session (null: unowned). False when the session does not exist.</summary>
    bool TryGetSessionOwner(string sessionId, out string? owner);

    /// <summary>
    /// Executes a WinDbg/CDB command in the specified session with job-based progress reporting
    /// </summary>
    /// <param name="jobId">Job ID for progress tracking</param>
    /// <param name="sessionId">ID of the session to execute the command in</param>
    /// <param name="command">The debugger command to execute</param>
    /// <param name="cancellationToken">Token to cancel the operation</param>
    /// <returns>Output from the debugger command</returns>
    Task<string> ExecuteCommandAsync(string jobId, string sessionId, string command, CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies the user command policy (Security:AllowUnsafeCommands / AllowedCommands) without running anything.
    /// </summary>
    /// <exception cref="ArgumentException">The command is refused; the message names the reason.</exception>
    void ValidateCommand(string command);

    /// <summary>
    /// Executes a command the service itself built (never user input), without the user command policy.
    /// </summary>
    Task<string> ExecuteInternalCommandAsync(string jobId, string sessionId, string command, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces a session's extra symbol paths and servers and reloads symbols, with job progress.
    /// Honours Security:AllowClientSymbolOverrides and validates the values (SymbolInputValidator).
    /// </summary>
    Task<string> SetSymbolsAsync(string jobId, string sessionId, Shared.Configuration.SymbolsConfiguration symbols, CancellationToken cancellationToken = default);

    /// <summary>The dump file loaded in a session; null when the session does not exist.</summary>
    string? GetDumpFile(string sessionId);

    /// <summary>
    /// Runs a comprehensive basic analysis in the specified session with job-based progress reporting
    /// </summary>
    /// <param name="jobId">Job ID for progress tracking</param>
    /// <param name="sessionId">ID of the session to analyze</param>
    /// <param name="cancellationToken">Token to cancel the operation</param>
    /// <returns>Analysis output from the debugger</returns>
    Task<string> ExecuteBasicAnalysisAsync(string jobId, string sessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes a predefined analysis in the specified session with job-based progress reporting
    /// </summary>
    /// <param name="jobId">Job ID for progress tracking</param>
    /// <param name="sessionId">ID of the session to analyze</param>
    /// <param name="analysisType">Type of predefined analysis to run</param>
    /// <param name="cancellationToken">Token to cancel the operation</param>
    /// <returns>Analysis output from the debugger</returns>
    Task<string> ExecutePredefinedAnalysisAsync(string jobId, string sessionId, AnalysisType analysisType, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancels a running session and terminates its CDB process
    /// </summary>
    /// <param name="sessionId">ID of the session to cancel</param>
    Task CancelSessionAsync(string sessionId);

    /// <summary>
    /// Closes, through <see cref="CancelSessionAsync"/>, every session with no load, command or
    /// analysis running and none for at least <paramref name="idleTimeout"/>. Returns the closed ids.
    /// </summary>
    Task<IReadOnlyList<string>> CloseIdleSessionsAsync(TimeSpan idleTimeout, CancellationToken cancellationToken = default);
}