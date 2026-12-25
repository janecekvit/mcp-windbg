using DumpAnalysisService.Infrastructure.Detection;
using Microsoft.Extensions.Logging;
using Moq;

namespace DumpAnalysisService.Tests.Infrastructure;

/// <summary>
/// Tests of the real package lookup. They hold on a machine with and without the WinDbg package.
/// </summary>
public class InstalledPackageLookupTests
{
    private readonly Mock<ILogger<InstalledPackageLookup>> _mockLogger = new();
    private readonly InstalledPackageLookup _installedPackageLookup;

    public InstalledPackageLookupTests()
    {
        _installedPackageLookup = new InstalledPackageLookup(_mockLogger.Object);
    }

    [Fact]
    public void GetPackageFolders_OfWinDbg_ReturnsExistingPackageFoldersOrNothing()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var packageFolders = _installedPackageLookup.GetPackageFolders("Microsoft.WinDbg_8wekyb3d8bbwe");

        Assert.All(packageFolders, packageFolder =>
        {
            Assert.True(Directory.Exists(packageFolder), packageFolder);
            Assert.StartsWith("Microsoft.WinDbg_", Path.GetFileName(packageFolder));
        });
        _VerifyWarnings(Times.Never());
    }

    [Fact]
    public void GetPackageFolders_OfAPackageThatIsNotInstalled_ReturnsNothingWithoutAWarning()
    {
        if (!OperatingSystem.IsWindows())
            return;

        Assert.Empty(_installedPackageLookup.GetPackageFolders("Contoso.NotInstalled_8wekyb3d8bbwe"));
        _VerifyWarnings(Times.Never());
    }

    /// <summary>Windows refuses the malformed name; any other system does not have the calls at all.</summary>
    [Fact]
    public void GetPackageFolders_WhenTheLookupFails_ReturnsNothingAndWarns()
    {
        Assert.Empty(_installedPackageLookup.GetPackageFolders("not a package family name"));
        _VerifyWarnings(Times.Once());
    }

    private void _VerifyWarnings(Times times) => _mockLogger.Verify(
        logger => logger.Log(
            LogLevel.Warning,
            It.IsAny<EventId>(),
            It.IsAny<It.IsAnyType>(),
            It.IsAny<Exception?>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
        times);
}
