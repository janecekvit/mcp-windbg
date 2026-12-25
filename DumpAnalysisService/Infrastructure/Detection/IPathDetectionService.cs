namespace DumpAnalysisService.Infrastructure.Detection;

/// <summary>
/// Infrastructure service for detecting CDB installations on the system.
/// Searches standard Windows SDK installation paths and the Microsoft Store edition of WinDbg.
/// </summary>
public interface IPathDetectionService
{
    /// <summary>
    /// Detects available CDB installations on the system
    /// </summary>
    /// <returns>Tuple containing CDB path and list of all found debugger paths</returns>
    List<string> DetectDebuggerPaths();

    /// <summary>
    /// Gets the best available CDB debugger path
    /// </summary>
    /// <returns>Path to the CDB debugger executable</returns>
    string? GetBestDebuggerPath();
}
