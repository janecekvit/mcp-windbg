using DumpAnalysisService.Infrastructure.Debugger;
using DumpAnalysisService.Infrastructure.Detection;
using DumpAnalysisService.Security;
using DumpAnalysisService.Services;
using Microsoft.Extensions.Options;
using Shared.Configuration;

namespace DumpAnalysisService.Factories;

/// <summary>
/// Factory for creating CDB session instances with infrastructure dependencies injected.
/// Handles construction of CdbProcessManager and SymbolPathBuilder for each session.
/// Symbol configuration is received per-request from MCP server.
/// </summary>
public sealed class CdbSessionFactory : ICdbSessionFactory
{
    private readonly ILogger<CdbSessionService> _sessionLogger;
    private readonly ILogger<CdbProcessManager> _processLogger;
    private readonly ILogger<SymbolPathBuilder> _symbolLogger;
    private readonly IAnalysisService _analysisService;
    private readonly IPathDetectionService _pathDetectionService;
    private readonly DebuggerConfiguration _debuggerConfig;
    private readonly SecurityOptions _securityOptions;
    private readonly ILogger<CdbSessionFactory> _factoryLogger;
    private readonly string _cdbPath;

    public CdbSessionFactory(
        ILogger<CdbSessionService> sessionLogger,
        ILogger<CdbProcessManager> processLogger,
        ILogger<SymbolPathBuilder> symbolLogger,
        IAnalysisService analysisService,
        IPathDetectionService pathDetectionService,
        DebuggerConfiguration debuggerConfig,
        IOptions<SecurityOptions> securityOptions,
        ILogger<CdbSessionFactory> factoryLogger)
    {
        _sessionLogger = sessionLogger;
        _processLogger = processLogger;
        _symbolLogger = symbolLogger;
        _analysisService = analysisService;
        _pathDetectionService = pathDetectionService;
        _debuggerConfig = debuggerConfig;
        _securityOptions = securityOptions.Value;
        _factoryLogger = factoryLogger;

        // Detect or validate CDB path during factory construction
        var path = _pathDetectionService.GetBestDebuggerPath();
        if (string.IsNullOrWhiteSpace(path))
        {
            factoryLogger.LogError("No valid CDB installation found on the system.");
            throw new InvalidOperationException("CDB debugger not found. Please ensure it is installed.");
        }

        _cdbPath = path;
        factoryLogger.LogInformation("Auto-detected debugger path: {Path}", path);
    }

    public ICdbSessionService CreateSession(
        string sessionId,
        SymbolsConfiguration? symbols = null)
    {
        if (!_securityOptions.AllowClientSymbolOverrides && _HasAnyValue(symbols))
        {
            _factoryLogger.LogWarning("Ignoring client symbol configuration for session {SessionId} (Security:AllowClientSymbolOverrides=false)", sessionId);
            symbols = null;
        }

        // Client values end up inside the cdb.exe symbol path argument
        SymbolInputValidator.Validate(symbols);

        // Create infrastructure components for this session
        var processManager = new CdbProcessManager(
            sessionId,
            _processLogger,
            _debuggerConfig.CdbEnvironmentVariables,
            _debuggerConfig.RestrictCdbChildProcesses,
            _debuggerConfig.MaxCommandOutputBytes);

        // Use symbol configuration from client, or fall back to defaults from configuration
        var symbolCache = symbols?.SymbolCache ?? _debuggerConfig.GetSymbolCachePath();
        var symbolPathExtra = symbols?.SymbolPathExtra ?? _debuggerConfig.DefaultSymbolPathExtra;
        var symbolServers = symbols?.SymbolServers;

        var symbolPathBuilder = new SymbolPathBuilder(
            symbolCache,
            symbolPathExtra,
            symbolServers,
            _debuggerConfig,
            _symbolLogger);

        // Create and return session service with infrastructure dependencies
        return new CdbSessionService(
            sessionId,
            _sessionLogger,
            _analysisService,
            processManager,
            symbolPathBuilder,
            _cdbPath);
    }

    private static bool _HasAnyValue(SymbolsConfiguration? symbols) =>
        symbols != null
        && (!string.IsNullOrEmpty(symbols.SymbolCache)
            || !string.IsNullOrEmpty(symbols.SymbolPathExtra)
            || !string.IsNullOrEmpty(symbols.SymbolServers));
}
