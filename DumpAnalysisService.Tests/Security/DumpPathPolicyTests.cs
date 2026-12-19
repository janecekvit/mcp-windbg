using System.IO.Pipes;
using DumpAnalysisService.Factories;
using DumpAnalysisService.Fingerprinting;
using DumpAnalysisService.Hubs;
using DumpAnalysisService.Providers;
using DumpAnalysisService.Security;
using DumpAnalysisService.Services;
using DumpAnalysisService.Tools;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using Moq;
using Shared.Configuration;
using Shared.Models;

namespace DumpAnalysisService.Tests.Security;

/// <summary>Security:AllowedDumpDirectories decides before anything looks at the dump file.</summary>
public sealed class DumpPathPolicyTests : IDisposable
{
    private const string Refusal = "Dump file is outside the directories allowed by Security:AllowedDumpDirectories";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "dumppolicy-" + Guid.NewGuid().ToString("N"));
    private readonly string _allowed;
    private readonly string _outside;
    private readonly JobManagerService _jobs;

    public DumpPathPolicyTests()
    {
        _allowed = Directory.CreateDirectory(Path.Combine(_root, "allowed")).FullName;
        _outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        File.WriteAllBytes(Path.Combine(_outside, "existing.dmp"), [0x4D, 0x44, 0x4D, 0x50]);

        var clients = new Mock<IHubClients>();
        clients.Setup(c => c.Group(It.IsAny<string>())).Returns(new Mock<IClientProxy>().Object);
        var hub = new Mock<IHubContext<ProgressHub>>();
        hub.Setup(h => h.Clients).Returns(clients.Object);
        _jobs = new JobManagerService(NullLogger<JobManagerService>.Instance, hub.Object);
    }

    public void Dispose()
    {
        _jobs.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private SecurityOptions _Options => new() { AllowedDumpDirectories = [_allowed] };

    private SessionManagerService _Sessions() =>
        new(NullLogger<SessionManagerService>.Instance, new Mock<ICdbSessionFactory>().Object, _jobs, Options.Create(_Options));

    private DumpTriageService _Triage() => new(NullLogger<DumpTriageService>.Instance, Options.Create(_Options));

    private DebuggerTools _Tools(ISessionManagerService sessions)
    {
        var headers = new Mock<ISymbolConfigurationProvider>();
        headers.Setup(h => h.GetConfiguration()).Returns(new SymbolsConfiguration());
        return new DebuggerTools(
            NullLogger<DebuggerTools>.Instance, _jobs, sessions, new Mock<IDiagnosticsService>().Object, headers.Object,
            _Triage(), new Mock<ICrashFingerprintService>().Object, Options.Create(_Options), new AuditLog(NullLogger<AuditLog>.Instance));
    }

    [Theory]
    [InlineData("existing.dmp")]
    [InlineData("missing.dmp")]
    public async Task CreateSession_OutsideTheAllowedDirectories_IsRefusedWhetherOrNotTheFileExists(string file)
    {
        using var sessions = _Sessions();

        var ex = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => sessions.CreateSessionWithDumpAsync("job", Path.Combine(_outside, file)));

        Assert.Equal(Refusal, ex.Message);
    }

    [Theory]
    [InlineData("existing.dmp")]
    [InlineData("missing.dmp")]
    public async Task Triage_OutsideTheAllowedDirectories_IsRefusedWhetherOrNotTheFileExists(string file)
    {
        var ex = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _Triage().TriageAsync(Path.Combine(_outside, file)));

        Assert.Equal(Refusal, ex.Message);
    }

    [Theory]
    [InlineData("existing.dmp")]
    [InlineData("missing.dmp")]
    public async Task LoadDumpTool_OutsideTheAllowedDirectories_IsRefusedWhetherOrNotTheFileExists(string file)
    {
        using var sessions = _Sessions();

        var ex = await Assert.ThrowsAsync<McpException>(() => _Tools(sessions).LoadDump(Path.Combine(_outside, file)));

        Assert.Equal(Refusal, ex.Message);
        Assert.Equal(JobState.Failed, Assert.Single(_jobs.GetAllJobs()).State);
    }

    [Fact]
    public async Task OutsideTheAllowedDirectories_ThePathIsNotOpened()
    {
        if (!OperatingSystem.IsWindows())
            return;

        // Looking up a named pipe connects to it, so the pipe shows whether anything touched the path.
        var name = $"dumppolicy-{Guid.NewGuid():N}";
        var path = $@"\\.\pipe\{name}";
        await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var connected = pipe.WaitForConnectionAsync();
        using var sessions = _Sessions();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _Triage().TriageAsync(path));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => sessions.CreateSessionWithDumpAsync("job", path));
        await Assert.ThrowsAsync<McpException>(() => _Tools(sessions).LoadDump(path));
        Assert.False(connected.IsCompleted);

        _ = File.Exists(path);
        await connected.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task MissingFileInsideTheAllowedDirectory_IsReportedAsNotFound()
    {
        var missing = Path.Combine(_allowed, "missing.dmp");
        using var sessions = _Sessions();

        await Assert.ThrowsAsync<FileNotFoundException>(() => sessions.CreateSessionWithDumpAsync("job", missing));
        await Assert.ThrowsAsync<FileNotFoundException>(() => _Triage().TriageAsync(missing));
        var ex = await Assert.ThrowsAsync<McpException>(() => _Tools(sessions).LoadDump(missing));
        Assert.Contains(missing, ex.Message);
    }

    [Fact]
    public void IsAllowed_ComparesFullPaths()
    {
        Assert.True(DumpPathPolicy.IsAllowed(Path.Combine(_allowed, "a.dmp"), _Options));
        Assert.True(DumpPathPolicy.IsAllowed(Path.Combine(_allowed, "sub", "..", "a~1.dmp"), _Options));
        Assert.False(DumpPathPolicy.IsAllowed(Path.Combine(_allowed, "..", "outside", "a.dmp"), _Options));
        Assert.False(DumpPathPolicy.IsAllowed(Path.Combine(_allowed + "-other", "a.dmp"), _Options));
        Assert.False(DumpPathPolicy.IsAllowed(_allowed, _Options));
    }

    [Theory]
    [InlineData(@"C:\dumps", @"C:\dumps\a.dmp", true)]
    [InlineData(@"C:\dumps\", @"c:\DUMPS\sub\..\a.dmp", true)]
    [InlineData(@"C:\dumps", @"C:\dumps\A~1\a.dmp", true)]
    [InlineData(@"C:\DUMPS~1", @"C:\dumps~1\a.dmp", true)]
    [InlineData(@"C:\dumps", @"C:\dumps\A~1\..\..\a.dmp", false)]
    [InlineData(@"C:\dumps", @"C:\dumps-other\a.dmp", false)]
    [InlineData(@"C:\dumps", @"C:\dumps", false)]
    [InlineData(@"C:\dumps", @"\\host.example\share\A~1\a.dmp", false)]
    [InlineData(@"C:\dumps", @"\\?\C:\dumps\..\a.dmp", false)]
    [InlineData(" ", @"C:\dumps\a.dmp", false)]
    public void IsAllowed_WindowsPathForms_AreComparedAsFullPaths(string directory, string path, bool expected)
    {
        if (!OperatingSystem.IsWindows())
            return;

        Assert.Equal(expected, DumpPathPolicy.IsAllowed(path, new SecurityOptions { AllowedDumpDirectories = [directory] }));
    }

    [Fact]
    public void IsAllowed_DoesNotLookUpShortNamesOfThePath()
    {
        if (!OperatingSystem.IsWindows())
            return;

        // Path.GetFullPath expands an 8.3 name by asking the file system; the policy compares the path as written.
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var shortName = Path.Combine(Path.GetPathRoot(programFiles)!, "PROGRA~1", "a.dmp");

        Assert.False(DumpPathPolicy.IsAllowed(shortName, new SecurityOptions { AllowedDumpDirectories = [programFiles] }));
    }

    [Fact]
    public void IsAllowed_DirectoryConfiguredByShortName_AcceptsTheLongPath()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var shortName = Path.Combine(Path.GetPathRoot(programFiles)!, "PROGRA~1");
        if (!string.Equals(Path.GetFullPath(shortName), programFiles, StringComparison.OrdinalIgnoreCase))
            return; // No 8.3 names on this volume.

        Assert.True(DumpPathPolicy.IsAllowed(Path.Combine(programFiles, "a.dmp"), new SecurityOptions { AllowedDumpDirectories = [shortName] }));
    }

    [Fact]
    public void IsAllowed_WithoutConfiguredDirectories_AcceptsAnyPath()
    {
        Assert.True(DumpPathPolicy.IsAllowed(@"\\host.example\share\a.dmp", new SecurityOptions()));
    }
}
