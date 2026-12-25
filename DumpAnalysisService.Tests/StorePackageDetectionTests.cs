using System.Runtime.InteropServices;
using DumpAnalysisService.Infrastructure.Detection;
using DumpAnalysisService.Infrastructure.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DumpAnalysisService.Tests;

/// <summary>
/// Detection of cdb.exe in the Microsoft Store edition of WinDbg. The package folders are temporary
/// directories with the layout of the real package; what is installed on the machine plays no part.
/// The tests that need such a folder return early outside Windows: the search patterns and the
/// architecture scoring use Windows paths.
/// </summary>
public sealed class StorePackageDetectionTests : IDisposable
{
    private const string WinDbgPackageFamilyName = "Microsoft.WinDbg_8wekyb3d8bbwe";

    private readonly string _rootDirectory = Path.Combine(Path.GetTempPath(), "store-package-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_rootDirectory))
            Directory.Delete(_rootDirectory, recursive: true);
    }

    [Fact]
    public void DetectDebuggerPaths_PackageInstalled_FindsCdbOfEveryArchitecture()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var packageFolder = _CreatePackageFolder("1.2506.12002.0", "amd64", "arm64", "x86");
        var service = _CreateService([packageFolder]);

        Assert.Equal(
            [_CdbIn(packageFolder, "amd64"), _CdbIn(packageFolder, "arm64"), _CdbIn(packageFolder, "x86")],
            service.DetectDebuggerPaths().Order());
    }

    [Fact]
    public void GetBestDebuggerPath_PackageInstalled_SelectsTheArchitectureOfTheSystem()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var packageFolder = _CreatePackageFolder("1.2506.12002.0", "amd64", "arm64", "x86");
        var systemArchitectureFolder = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => "amd64",
            Architecture.Arm64 => "arm64",
            _ => "x86"
        };

        Assert.Equal(_CdbIn(packageFolder, systemArchitectureFolder), _CreateService([packageFolder]).GetBestDebuggerPath());
    }

    [Fact]
    public void DetectDebuggerPaths_SeveralPackages_SearchesEachOfThem()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var firstPackageFolder = _CreatePackageFolder("1.2506.12002.0", "amd64");
        var packageFolderWithoutCdb = _CreatePackageFolder("1.2507.0.0");
        var lastPackageFolder = _CreatePackageFolder("1.2508.0.0", "amd64");
        var service = _CreateService([firstPackageFolder, packageFolderWithoutCdb, lastPackageFolder]);

        Assert.Equal([_CdbIn(firstPackageFolder, "amd64"), _CdbIn(lastPackageFolder, "amd64")], service.DetectDebuggerPaths());
    }

    [Fact]
    public void GetBestDebuggerPath_PackageAndSdkInstalled_PrefersThePackage()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var packageFolder = _CreatePackageFolder("1.2506.12002.0", "amd64", "arm64", "x86");
        var service = _CreateService([packageFolder], sdkPaths: [_CreateSdkCdb()]);

        Assert.StartsWith(packageFolder, service.GetBestDebuggerPath());
    }

    /// <summary>With administrator rights the WindowsApps folder can be listed, so both ways find the same file.</summary>
    [Fact]
    public void DetectDebuggerPaths_PackageFoundByLookupAndByWildcard_IsListedOnce()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var packageFolder = _CreatePackageFolder("1.2506.12002.0", "amd64");
        var cdbPath = _CdbIn(packageFolder, "amd64");
        var service = _CreateService([packageFolder], windowsAppsPaths: [cdbPath.ToUpperInvariant()]);

        Assert.Equal([cdbPath], service.DetectDebuggerPaths());
    }

    [Fact]
    public void GetBestDebuggerPath_LookupFails_StillSelectsTheSdkDebugger()
    {
        var sdkCdb = _CreateSdkCdb();

        // A failure of the real lookup, not of a mock: the family name is malformed.
        var realLookup = new InstalledPackageLookup(NullLogger<InstalledPackageLookup>.Instance);
        var failingLookup = new Mock<IInstalledPackageLookup>();
        failingLookup.Setup(lookup => lookup.GetPackageFolders(WinDbgPackageFamilyName))
            .Returns(() => realLookup.GetPackageFolders("not a package family name"));

        Assert.Equal(sdkCdb, _CreateService(failingLookup.Object, [sdkCdb], []).GetBestDebuggerPath());
        failingLookup.Verify(lookup => lookup.GetPackageFolders(WinDbgPackageFamilyName));
    }

    [Fact]
    public void GetBestDebuggerPath_NothingInstalled_SaysThatThePackageWasLookedUp()
    {
        var exception = Assert.Throws<FileNotFoundException>(() => _CreateService([]).GetBestDebuggerPath());

        Assert.StartsWith("CDB not found.", exception.Message);
        Assert.Contains(WinDbgPackageFamilyName, exception.Message);
        Assert.Contains(@"Windows Kits\*\Debuggers\*\cdb.exe", exception.Message);
    }

    private static PathDetectionService _CreateService(
        IReadOnlyList<string> packageFolders, string[]? sdkPaths = null, string[]? windowsAppsPaths = null)
    {
        var installedPackageLookup = new Mock<IInstalledPackageLookup>();
        installedPackageLookup.Setup(lookup => lookup.GetPackageFolders(It.IsAny<string>())).Returns([]);
        installedPackageLookup.Setup(lookup => lookup.GetPackageFolders(WinDbgPackageFamilyName)).Returns(packageFolders);
        return _CreateService(installedPackageLookup.Object, sdkPaths ?? [], windowsAppsPaths ?? []);
    }

    private static PathDetectionService _CreateService(
        IInstalledPackageLookup installedPackageLookup, string[] sdkPaths, string[] windowsAppsPaths)
    {
        // The two patterns below C:\Program Files get canned answers; the package folders are really listed.
        var realExpansion = new PathExpansionService(NullLogger<PathExpansionService>.Instance);
        var pathExpansion = new Mock<IPathExpansionService>();
        pathExpansion.Setup(expansion => expansion.ExpandWildcardPath(It.IsAny<string>()))
            .Returns((string pattern) => realExpansion.ExpandWildcardPath(pattern));
        pathExpansion.Setup(expansion => expansion.ExpandWildcardPath(It.Is<string>(pattern => pattern.StartsWith(@"C:\Program Files*\Windows Kits\"))))
            .Returns(sdkPaths);
        pathExpansion.Setup(expansion => expansion.ExpandWildcardPath(It.Is<string>(pattern => pattern.StartsWith(@"C:\Program Files\WindowsApps\"))))
            .Returns(windowsAppsPaths);

        return new PathDetectionService(NullLogger<PathDetectionService>.Instance, pathExpansion.Object, installedPackageLookup);
    }

    private string _CreatePackageFolder(string version, params string[] architectures)
    {
        var packageFolder = Path.Combine(_rootDirectory, "WindowsApps", $"Microsoft.WinDbg_{version}_x64__8wekyb3d8bbwe");
        Directory.CreateDirectory(Path.Combine(packageFolder, "Images"));
        foreach (var architecture in architectures)
            _CreateFile(_CdbIn(packageFolder, architecture));

        return packageFolder;
    }

    private string _CreateSdkCdb() => _CreateFile(Path.Combine(_rootDirectory, "Windows Kits", "10", "Debuggers", "x64", "cdb.exe"));

    private static string _CdbIn(string packageFolder, string architecture) => Path.Combine(packageFolder, architecture, "cdb.exe");

    private static string _CreateFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, []);
        return path;
    }
}
