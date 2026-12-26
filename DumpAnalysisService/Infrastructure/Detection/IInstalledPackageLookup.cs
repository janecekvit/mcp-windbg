namespace DumpAnalysisService.Infrastructure.Detection;

/// <summary>
/// Asks Windows where a packaged (Microsoft Store) application is installed.
/// </summary>
public interface IInstalledPackageLookup
{
    /// <summary>
    /// Returns the install folders of the packages of a family that are registered for the current user.
    /// Never throws: when Windows cannot answer, the reason is logged as a warning and the result is empty.
    /// </summary>
    /// <param name="packageFamilyName">Package family name, e.g. "Microsoft.WinDbg_8wekyb3d8bbwe"</param>
    /// <returns>Full paths of the package folders; empty when no such package is registered</returns>
    IReadOnlyList<string> GetPackageFolders(string packageFamilyName);
}
