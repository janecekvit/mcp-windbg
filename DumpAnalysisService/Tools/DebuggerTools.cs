using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.Json;
using DumpAnalysisService.Providers;
using DumpAnalysisService.Fingerprinting;
using DumpAnalysisService.Security;
using DumpAnalysisService.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Shared;
using Shared.Configuration;
using Shared.Models;

namespace DumpAnalysisService.Tools;

/// <summary>
/// MCP Tools for Windows memory dump debugging using WinDbg/CDB
/// These tools create jobs and wait for completion, forwarding progress to MCP client
/// </summary>
[McpServerToolType]
public class DebuggerTools
{
    private readonly ILogger<DebuggerTools> _logger;
    private readonly IJobManagerService _jobManager;
    private readonly ISessionManagerService _sessionManager;
    private readonly IDiagnosticsService _diagnosticsService;
    private readonly ISymbolConfigurationProvider _symbolConfigProvider;
    private readonly IDumpTriageService _triage;
    private readonly ICrashFingerprintService _fingerprints;
    private readonly SecurityOptions _security;
    private readonly DebuggerConfiguration _debuggerConfig;
    private readonly AuditLog _audit;

    public DebuggerTools(
        ILogger<DebuggerTools> logger,
        IJobManagerService jobManager,
        ISessionManagerService sessionManager,
        IDiagnosticsService diagnosticsService,
        ISymbolConfigurationProvider symbolConfigProvider,
        IDumpTriageService triage,
        ICrashFingerprintService fingerprints,
        IOptions<SecurityOptions> security,
        AuditLog audit,
        DebuggerConfiguration? debuggerConfig = null)
    {
        _logger = logger;
        _jobManager = jobManager;
        _sessionManager = sessionManager;
        _diagnosticsService = diagnosticsService;
        _symbolConfigProvider = symbolConfigProvider;
        _triage = triage;
        _fingerprints = fingerprints;
        _security = security.Value;
        _debuggerConfig = debuggerConfig ?? new DebuggerConfiguration();
        _audit = audit;
    }

    /// <summary>
    /// The caller of the tool call, set by the call-tool filter (<see cref="McpCallerContext"/>).
    /// With authentication configured, a call without an identity is refused, never treated as unrestricted.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Authentication is required and the call carries no identity.</exception>
    private Caller _Caller()
    {
        var caller = Caller.From(McpCallerContext.User, _security, McpCallerContext.McpSessionId);
        if (caller.Permission == DumpPermission.None)
            throw new UnauthorizedAccessException("The tool call carries no authenticated caller");
        return caller;
    }

    [McpServerTool(UseStructuredContent = true, ReadOnly = true)]
    [Authorize(Policy = DumpPolicies.Analyze)]
    [Description("Instant first look at a dump without the debugger or symbols: dump type and contents, OS, process (WoW64, debug build), " +
        "the exception classified (null pointer, use-after-free pattern, call into an unloaded DLL, DEP, fail-fast code, C++ type and message, " +
        "delay-load DLL), faulting registers, busiest threads and thread names, memory and handle pressure, non-Windows modules with PDB keys and " +
        "whether their symbols are already cached, .NET runtime, kernel bug check decoding, and suggested next steps. Run it before load_dump, which can take minutes.")]
    public async Task<DumpTriageResult> TriageDump(
        [Description("Path to the memory dump file (.dmp)")] string dump_file_path,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Tool triage_dump called with dump_file_path: {DumpFilePath}", dump_file_path);

        if (string.IsNullOrWhiteSpace(dump_file_path))
            throw new ArgumentException("Dump file path is required", nameof(dump_file_path));

        // Same symbol cache as load_dump: X-Symbol-Cache header, else the server default.
        var symbolCache = _symbolConfigProvider.GetConfiguration().SymbolCache;
        var caller = _Caller();
        var jobId = _jobManager.CreateJob(JobOperationType.TriageDump, owner: caller.Id);
        _audit.Record(caller, "triage-dump", detail: dump_file_path);

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await _triage.TriageAsync(dump_file_path, symbolCache, cancellationToken);
                await _jobManager.CompleteJobAsync(jobId, JsonSerializer.Serialize(result, JsonSerializerOptions.Web));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Job {JobId} failed", jobId);
                await _jobManager.FailJobAsync(jobId, ToolErrors.ClientMessage(ex));
            }
        }, cancellationToken);

        var json = await _WaitForJobCompletionAsync(jobId, progress, cancellationToken);
        return JsonSerializer.Deserialize<DumpTriageResult>(json, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Triage returned no result");
    }

    [McpServerTool(UseStructuredContent = true)]
    [Authorize(Policy = DumpPolicies.Analyze)]
    [Description("Reduce the crash in a loaded session to a stable fingerprint (12 hex characters over the exception code and the top " +
        "meaningful frames of the faulting stack, ignoring dispatcher, RaiseException, abort and WER frames, offsets, template arguments " +
        "and recursion depth), so dumps of the same defect group together across machines, ASLR and rebuilds. Records it in the crash " +
        "group registry and says whether it is new or how many dumps had it before. Quality: exact, partial, or weak (not grouped).")]
    public async Task<CrashFingerprintResult> FingerprintCrash(
        [Description("Debugging session ID (from load_dump)")] string session_id,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Tool fingerprint_crash called with session_id: {SessionId}", session_id);

        if (string.IsNullOrWhiteSpace(session_id))
            throw new ArgumentException("Session ID is required", nameof(session_id));

        var caller = _Caller();
        _sessionManager.EnsureSessionAccess(caller, session_id);
        var jobId = _jobManager.CreateJob(JobOperationType.FingerprintCrash, session_id, caller.Id);
        _audit.Record(caller, "fingerprint-crash", session_id);

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await _fingerprints.FingerprintAsync(jobId, session_id, cancellationToken);
                await _jobManager.CompleteJobAsync(jobId, JsonSerializer.Serialize(result, JsonSerializerOptions.Web));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Job {JobId} failed", jobId);
                await _jobManager.FailJobAsync(jobId, ToolErrors.ClientMessage(ex));
            }
        }, cancellationToken);

        var json = await _WaitForJobCompletionAsync(jobId, progress, cancellationToken);
        return JsonSerializer.Deserialize<CrashFingerprintResult>(json, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Fingerprinting returned no result");
    }

    [McpServerTool(UseStructuredContent = true, ReadOnly = true)]
    [Authorize(Policy = DumpPolicies.Read)]
    [Description("List the known crash groups (fingerprints recorded by fingerprint_crash), most recently seen first: title, " +
        "exception, frames, quality, first and last seen, and how many distinct dumps had each.")]
    public async Task<CrashGroupList> ListCrashGroups(CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Tool list_crash_groups called");
        return await _fingerprints.ListGroupsAsync(cancellationToken);
    }

    [McpServerTool(UseStructuredContent = true, OutputSchemaType = typeof(LoadDumpResult))]
    [Authorize(Policy = DumpPolicies.Analyze)]
    [Description("Load a memory dump file and create a new CDB debugging session. The text result is the session id; " +
        "the structured result adds the dump path, kind (user-full, user-mini, kernel) and architecture. " +
        "Symbol arguments override the client's X-Symbol-* headers, which override the server defaults.")]
    public async Task<CallToolResult> LoadDump(
        [Description("Path to the memory dump file (.dmp)")] string dump_file_path,
        [Description("Optional: local symbol cache directory for this session")] string? symbol_cache = null,
        [Description("Optional: semicolon-separated extra symbol paths (local directories; other locations only if the server allows them)")] string? symbol_path_extra = null,
        [Description("Optional: semicolon-separated extra symbol servers (https URLs; the server's defaults stay in the path)")] string? symbol_servers = null,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Tool load_dump called with dump_file_path: {DumpFilePath}", dump_file_path);

        // Validate dump file
        if (string.IsNullOrWhiteSpace(dump_file_path))
            throw new ArgumentException("Dump file path is required", nameof(dump_file_path));

        try
        {
            // A path outside the allowed directories is not looked up: the job below records and refuses it.
            if (DumpPathPolicy.IsAllowed(dump_file_path, _security) && !File.Exists(dump_file_path))
                throw new FileNotFoundException($"Dump file not found: {dump_file_path}", dump_file_path);

            // Priority: tool arguments > X-Symbol-* headers > appsettings (applied in CdbSessionFactory).
            var fromArguments = new SymbolsConfiguration(symbol_cache, symbol_path_extra, symbol_servers);
            SymbolInputValidator.Validate(fromArguments);
            SymbolLocationPolicy.EnsureAllowed(fromArguments, _debuggerConfig.AllowedSymbolLocations);

            var fromHeaders = _symbolConfigProvider.GetConfiguration();
            var symbols = new SymbolsConfiguration(
                _NullIfEmpty(symbol_cache) ?? fromHeaders.SymbolCache,
                _NullIfEmpty(symbol_path_extra) ?? fromHeaders.SymbolPathExtra,
                _NullIfEmpty(symbol_servers) ?? fromHeaders.SymbolServers);

            // Create job
            var caller = _Caller();
            var jobId = _jobManager.CreateJob(JobOperationType.LoadDump, owner: caller.Id);
            _audit.Record(caller, "load-dump", detail: dump_file_path);
            _logger.LogInformation("Created job {JobId} for loading dump", jobId);

            // Start background operation
            _ = Task.Run(async () =>
            {
                try
                {
                    var sessionId = await _sessionManager.CreateSessionWithDumpAsync(
                        jobId,
                        dump_file_path,
                        symbols,
                        caller.Id,
                        cancellationToken);
                    await _jobManager.CompleteJobAsync(jobId, sessionId);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Job {JobId} failed", jobId);
                    await _jobManager.FailJobAsync(jobId, ToolErrors.ClientMessage(ex));
                }
            }, cancellationToken);

            // Wait for job completion with progress reporting
            var sessionId = await _WaitForJobCompletionAsync(jobId, progress, cancellationToken);

            var (kind, architecture) = DumpDescription.Read(dump_file_path);
            var result = new LoadDumpResult(sessionId, dump_file_path, kind, architecture);
            return new CallToolResult
            {
                // Clients parse the text as the bare session id.
                Content = [new TextContentBlock { Text = sessionId }],
                StructuredContent = JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web),
            };
        }
        catch (FileNotFoundException ex)
        {
            // Domain-meaningful translation: surface a friendlier error message to MCP clients
            _logger.LogError(ex, "Dump file not found: {Message}", ex.Message);
            throw new McpException($"Dump file not found: {ex.FileName ?? dump_file_path}", ex);
        }
    }

    [McpServerTool]
    [Authorize(Policy = DumpPolicies.Analyze)]
    [Description("Execute a WinDbg/CDB command in an existing debugging session")]
    public async Task<string> ExecuteCommand(
        [Description("ID of the debugging session")] string session_id,
        [Description("WinDbg/CDB command to execute (e.g., 'kb', '!analyze -v', 'dt'); one line of read-only inspection commands, separated by ';'")] string command,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Tool execute_command called with session_id: {SessionId}, command: {Command}",
            session_id, command);

        if (string.IsNullOrWhiteSpace(session_id))
            throw new ArgumentException("Session ID is required", nameof(session_id));

        if (string.IsNullOrWhiteSpace(command))
            throw new ArgumentException("Command is required", nameof(command));

        var caller = _Caller();
        _sessionManager.EnsureSessionAccess(caller, session_id);

        // Refuse before creating a job, so the client gets the policy's reason at once.
        _sessionManager.ValidateCommand(command);

        var jobId = _jobManager.CreateJob(JobOperationType.ExecuteCommand, session_id, caller.Id);
        _audit.Record(caller, "execute-command", session_id, command);
        _logger.LogInformation("Created job {JobId} for executing command", jobId);

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await _sessionManager.ExecuteCommandAsync(jobId, session_id, command, cancellationToken);
                await _jobManager.CompleteJobAsync(jobId, result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Job {JobId} failed", jobId);
                await _jobManager.FailJobAsync(jobId, ToolErrors.ClientMessage(ex));
            }
        }, cancellationToken);

        return await _WaitForJobCompletionAsync(jobId, progress, cancellationToken);
    }

    [McpServerTool]
    [Authorize(Policy = DumpPolicies.Analyze)]
    [Description("Run a comprehensive basic analysis of the loaded dump (equivalent to the PowerShell script)")]
    public async Task<string> BasicAnalysis(
        [Description("ID of the debugging session")] string session_id,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Tool basic_analysis called with session_id: {SessionId}", session_id);

        if (string.IsNullOrWhiteSpace(session_id))
            throw new ArgumentException("Session ID is required", nameof(session_id));

        var caller = _Caller();
        _sessionManager.EnsureSessionAccess(caller, session_id);
        var jobId = _jobManager.CreateJob(JobOperationType.BasicAnalysis, session_id, caller.Id);
        _audit.Record(caller, "basic-analysis", session_id);
        _logger.LogInformation("Created job {JobId} for basic analysis", jobId);

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await _sessionManager.ExecuteBasicAnalysisAsync(jobId, session_id, cancellationToken);
                await _jobManager.CompleteJobAsync(jobId, result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Job {JobId} failed", jobId);
                await _jobManager.FailJobAsync(jobId, ToolErrors.ClientMessage(ex));
            }
        }, cancellationToken);

        return await _WaitForJobCompletionAsync(jobId, progress, cancellationToken);
    }

    [McpServerTool]
    [Authorize(Policy = DumpPolicies.Analyze)]
    [Description("Run a predefined analysis on the loaded dump (basic, exception, threads, heap, modules, handles, locks, memory, drivers, processes)")]
    public async Task<string> PredefinedAnalysis(
        [Description("ID of the debugging session")] string session_id,
        [Description("Type of analysis to run")]
        [AllowedValues("basic", "exception", "threads", "heap", "modules", "handles", "locks", "memory", "drivers", "processes")]
        string analysis_type,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Tool predefined_analysis called with session_id: {SessionId}, analysis_type: {AnalysisType}",
            session_id, analysis_type);

        if (string.IsNullOrWhiteSpace(session_id))
            throw new ArgumentException("Session ID is required", nameof(session_id));

        if (string.IsNullOrWhiteSpace(analysis_type))
            throw new ArgumentException("Analysis type is required", nameof(analysis_type));

        var parsedAnalysisType = analysis_type.ToAnalysisType();

        var caller = _Caller();
        _sessionManager.EnsureSessionAccess(caller, session_id);
        var jobId = _jobManager.CreateJob(JobOperationType.PredefinedAnalysis, session_id, caller.Id);
        _audit.Record(caller, "predefined-analysis", session_id, analysis_type);
        _logger.LogInformation("Created job {JobId} for predefined analysis", jobId);

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await _sessionManager.ExecutePredefinedAnalysisAsync(jobId, session_id, parsedAnalysisType, cancellationToken);
                await _jobManager.CompleteJobAsync(jobId, result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Job {JobId} failed", jobId);
                await _jobManager.FailJobAsync(jobId, ToolErrors.ClientMessage(ex));
            }
        }, cancellationToken);

        return await _WaitForJobCompletionAsync(jobId, progress, cancellationToken);
    }

    [McpServerTool]
    [Authorize(Policy = DumpPolicies.Analyze)]
    [Description("Close a debugging session and free resources")]
    public async Task<string> CloseSession(
        [Description("ID of the debugging session to close")] string session_id,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Tool close_session called with session_id: {SessionId}", session_id);

        if (string.IsNullOrWhiteSpace(session_id))
            throw new ArgumentException("Session ID is required", nameof(session_id));

        var caller = _Caller();
        _sessionManager.EnsureSessionAccess(caller, session_id);
        var jobId = _jobManager.CreateJob(JobOperationType.CloseSession, session_id, caller.Id);
        _audit.Record(caller, "close-session", session_id);
        _logger.LogInformation("Created job {JobId} for closing session", jobId);

        _ = Task.Run(async () =>
        {
            try
            {
                await _sessionManager.CancelSessionAsync(session_id);
                await _jobManager.CompleteJobAsync(jobId, $"Session {session_id} closed successfully");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Job {JobId} failed", jobId);
                await _jobManager.FailJobAsync(jobId, ToolErrors.ClientMessage(ex));
            }
        }, cancellationToken);

        return await _WaitForJobCompletionAsync(jobId, progress, cancellationToken);
    }

    [McpServerTool]
    [Authorize(Policy = DumpPolicies.Analyze)]
    [Description("Change the extra symbol paths and symbol servers of a loaded session and reload symbols (.sympath, then .reload). " +
        "Omitted values fall back to the server defaults; the session's symbol cache stays as it is.")]
    public async Task<string> SetSymbols(
        [Description("ID of the debugging session")] string session_id,
        [Description("Optional: semicolon-separated extra symbol paths (local directories; other locations only if the server allows them)")] string? symbol_path_extra = null,
        [Description("Optional: semicolon-separated extra symbol servers (https URLs)")] string? symbol_servers = null,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Tool set_symbols called with session_id: {SessionId}", session_id);

        if (string.IsNullOrWhiteSpace(session_id))
            throw new ArgumentException("Session ID is required", nameof(session_id));

        var symbols = new SymbolsConfiguration(null, _NullIfEmpty(symbol_path_extra), _NullIfEmpty(symbol_servers));
        SymbolInputValidator.Validate(symbols);
        SymbolLocationPolicy.EnsureAllowed(symbols, _debuggerConfig.AllowedSymbolLocations);

        var caller = _Caller();
        _sessionManager.EnsureSessionAccess(caller, session_id);
        var jobId = _jobManager.CreateJob(JobOperationType.SetSymbols, session_id, caller.Id);
        _audit.Record(caller, "set-symbols", session_id, $"extra={symbols.SymbolPathExtra ?? "-"} servers={symbols.SymbolServers ?? "-"}");

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await _sessionManager.SetSymbolsAsync(jobId, session_id, symbols, cancellationToken);
                await _jobManager.CompleteJobAsync(jobId, result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Job {JobId} failed", jobId);
                await _jobManager.FailJobAsync(jobId, ex.Message);
            }
        }, cancellationToken);

        return await _WaitForJobCompletionAsync(jobId, progress, cancellationToken);
    }

    private static string? _NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    [McpServerTool]
    [Authorize(Policy = DumpPolicies.Read)]
    [Description("List all jobs with their current status, optionally filtered by state (Queued, Running, Completed, Failed, Cancelled)")]
    public Task<string> ListJobs(
        [Description("Optional filter by job state (Queued, Running, Completed, Failed, Cancelled)")] string? state = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Tool list_jobs called with state filter: {State}", state ?? "none");

        JobState? jobState = null;
        if (!string.IsNullOrWhiteSpace(state))
        {
            if (!Enum.TryParse<JobState>(state, ignoreCase: true, out var parsedState))
                throw new ArgumentException($"Invalid job state: {state}. Valid values: Queued, Running, Completed, Failed, Cancelled", nameof(state));
            jobState = parsedState;
        }

        var caller = _Caller();
        var jobs = _jobManager.GetAllJobs(jobState).Where(job => _jobManager.CanAccessJob(caller, job.JobId)).ToList();

        // Format as readable text
        var sb = new StringBuilder();
        sb.AppendLine($"Jobs ({jobs.Count}):");
        sb.AppendLine();

        foreach (var job in jobs)
        {
            var statusEmoji = job.State switch
            {
                JobState.Queued => "Queued",
                JobState.Running => "Running",
                JobState.Completed => "Completed",
                JobState.Failed => "Failed",
                JobState.Cancelled => "Cancelled",
                _ => "Unknown"
            };

            sb.AppendLine($"Job {job.JobId}:");
            sb.AppendLine($"  State: {statusEmoji}");
            sb.AppendLine($"  Progress: {job.Progress:F1}%");
            if (!string.IsNullOrWhiteSpace(job.SessionId))
                sb.AppendLine($"  Session: {job.SessionId}");
            if (!string.IsNullOrWhiteSpace(job.Message))
                sb.AppendLine($"  Message: {job.Message}");
            sb.AppendLine();
        }

        return Task.FromResult(sb.ToString());
    }

    [McpServerTool]
    [Authorize(Policy = DumpPolicies.Read)]
    [Description("List all available predefined analyses with descriptions")]
    public Task<string> ListAnalyses(CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Tool list_analyses called");

        var analyses = _diagnosticsService.GetAvailableAnalyses();

        // Format as readable text
        var sb = new StringBuilder();
        sb.AppendLine($"Available Analyses ({analyses.Count}):");
        sb.AppendLine();

        foreach (var analysis in analyses)
        {
            sb.AppendLine($"• {analysis.Name}");
            sb.AppendLine($"  {analysis.Description}");
            sb.AppendLine();
        }

        return Task.FromResult(sb.ToString());
    }

    [McpServerTool]
    [Authorize(Policy = DumpPolicies.Read)]
    [Description("Detect available CDB/WinDbg installations on the system")]
    public Task<string> DetectDebuggers(CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Tool detect_debuggers called");

        var result = _diagnosticsService.DetectDebuggers();

        // Format as readable text
        var sb = new StringBuilder();
        sb.AppendLine("Debugger Detection:");
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(result.CdbPath))
            sb.AppendLine($"CDB: {result.CdbPath}");
        else
            sb.AppendLine("CDB: Not found");

        if (result.FoundPaths.Any())
        {
            sb.AppendLine();
            sb.AppendLine("Other detected paths:");
            foreach (var path in result.FoundPaths)
                sb.AppendLine($"  • {path}");
        }

        return Task.FromResult(sb.ToString());
    }

    /// <summary>
    /// Waits for a job to complete, polling job status and forwarding progress to MCP client
    /// </summary>
    private async Task<string> _WaitForJobCompletionAsync(
        string jobId,
        IProgress<ProgressNotificationValue>? progress,
        CancellationToken cancellationToken)
    {
        var pollInterval = TimeSpan.FromMilliseconds(Constants.Jobs.DefaultPollIntervalMs);
        var maxWaitTime = TimeSpan.FromMilliseconds(Constants.Jobs.DefaultMaxWaitTimeMs);
        var startTime = DateTime.UtcNow;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Check timeout
            if (DateTime.UtcNow - startTime > maxWaitTime)
                throw new TimeoutException($"Job {jobId} timed out after {maxWaitTime.TotalMinutes} minutes");

            // Get job status
            var jobStatus = _jobManager.GetJobStatus(jobId);

            // Report progress to MCP client
            progress?.Report(new ProgressNotificationValue
            {
                Progress = (float)jobStatus.Progress,
                Total = 100.0f,
                Message = jobStatus.Message
            });

            // Check if job is complete
            if (jobStatus.State == JobState.Completed)
            {
                _logger.LogInformation("Job {JobId} completed successfully", jobId);
                return jobStatus.Result ?? "Operation completed successfully";
            }

            if (jobStatus.State == JobState.Failed)
            {
                var errorMessage = jobStatus.Error ?? "Unknown error";
                _logger.LogError("Job {JobId} failed: {Error}", jobId, errorMessage);
                // The job stores the client-facing message (ToolErrors.ClientMessage), never internals.
                throw new McpException(errorMessage);
            }

            if (jobStatus.State == JobState.Cancelled)
            {
                _logger.LogWarning("Job {JobId} was cancelled", jobId);
                throw new OperationCanceledException($"Job {jobId} was cancelled");
            }

            // Wait before next poll
            await Task.Delay(pollInterval, cancellationToken);
        }
    }
}
