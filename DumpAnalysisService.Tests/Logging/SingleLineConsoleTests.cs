using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using DumpAnalysisService.Logging;
using DumpAnalysisService.Security;
using DumpAnalysisService.Tests.Security;
using FsCheck;
using FsCheck.Xunit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DumpAnalysisService.Tests.Logging;

/// <summary>
/// What the console shows for log entries with line breaks and control characters in their values.
/// The tests replace <see cref="Console.Out"/>, so they run in the non-parallel collection.
/// </summary>
[Collection(InProcessServiceCollection.Name)]
public sealed partial class SingleLineConsoleTests
{
    private const string Category = "Test.Category";
    private static readonly string[] LineBreaks = ["\r\n", "\n", "\r", "\u0085", "\u2028", "\u2029"];

    public static TheoryData<string> LineBreakData => [.. LineBreaks];

    /// <summary>The start of an entry as the simple formatter writes it.</summary>
    [GeneratedRegex(@"^(trce|dbug|info|warn|fail|crit): ")]
    private static partial Regex EntryStart();

    private static string _CaptureConsole(Action action)
    {
        var original = Console.Out;
        using var output = new StringWriter();
        Console.SetOut(output);
        try
        {
            action();
        }
        finally
        {
            Console.SetOut(original);
        }

        return output.ToString();
    }

    /// <summary>The console output of a logging setup; disposing it flushes the console queue.</summary>
    private static string _Log(Action<ILoggerFactory> log, Dictionary<string, string?>? settings = null, bool frameworkConsole = false) =>
        _Log((factory, _) => log(factory), settings, frameworkConsole);

    private static string _Log(Action<ILoggerFactory, IConfigurationRoot> log, Dictionary<string, string?>? settings = null, bool frameworkConsole = false) =>
        _CaptureConsole(() =>
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings ?? []).Build();
            using var services = new ServiceCollection()
                .AddLogging(logging =>
                {
                    logging.AddConfiguration(configuration.GetSection("Logging"));
                    if (frameworkConsole)
                        logging.AddConsole();
                    else
                        logging.AddSingleLineConsole();
                })
                .BuildServiceProvider();
            log(services.GetRequiredService<ILoggerFactory>(), configuration);
        });

    /// <summary>Lines as any viewer may split them: at every Unicode line break.</summary>
    private static string[] _Lines(string output) =>
        output.Split(LineBreaks, StringSplitOptions.RemoveEmptyEntries);

    private static Exception _Thrown(Exception exception)
    {
        try
        {
            throw exception;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    [Theory]
    [MemberData(nameof(LineBreakData))]
    public void Message_WithALineBreak_StaysOnOneLine(string lineBreak)
    {
        var value = $@"C:\new{lineBreak}info: Other[0]";

        var output = _Log(factory => factory.CreateLogger(Category).LogInformation(7, "Loaded {Path}", value));

        var escaped = string.Concat(lineBreak.Select(c => $@"\u{(int)c:X4}"));
        Assert.Equal([$"info: {Category}[7]", $@"      Loaded C:\new{escaped}info: Other[0]"], _Lines(output));
    }

    [Fact]
    public void Message_WithControlCharacters_ShowsThemEscaped()
    {
        var output = _Log(factory => factory.CreateLogger(Category).LogInformation("a\u001b[2Jb\tc\u0000d\u009be"));

        Assert.Equal(@"      a\u001B[2Jb\u0009c\u0000d\u009Be", _Lines(output)[1]);
    }

    [Fact]
    public void AuditEntry_CallerNameWithALineBreak_StaysOnOneLine()
    {
        var caller = new Caller("id-1", "user\r\ninfo: Other[0]\n      AUDIT other", DumpPermission.Analyze);

        var output = _Log(factory => new AuditLog(factory.CreateLogger<AuditLog>()).Record(caller, "load-dump", detail: @"C:\a.dmp"));

        Assert.Equal(2, _Lines(output).Length);
        Assert.Single(_Lines(output), line => EntryStart().IsMatch(line));
        Assert.Single(_Lines(output), line => line.TrimStart().StartsWith("AUDIT ", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(LineBreakData))]
    public void Exception_MessageWithALineBreak_StaysOnOneLineAndKeepsTheStackTrace(string lineBreak)
    {
        var exception = _Thrown(new InvalidOperationException(
            $"outer{lineBreak}info: Other[0]{lineBreak}      AUDIT other",
            _Thrown(new FileNotFoundException("inner", $"x{lineBreak}fail: Other[0]"))));

        var lines = _Lines(_Log(factory => factory.CreateLogger(Category).LogError(exception, "failed")));

        Assert.Single(lines, line => EntryStart().IsMatch(line));
        Assert.DoesNotContain(lines, line => line.TrimStart().StartsWith("AUDIT", StringComparison.Ordinal));
        Assert.All(lines.Skip(1), line => Assert.StartsWith("      ", line));
        Assert.Contains(lines, line => line.StartsWith("       ---> System.IO.FileNotFoundException: inner", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("      File name: 'x", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("         --- End of inner exception stack trace ---", StringComparison.Ordinal));
        Assert.Equal(2, lines.Count(line => line.StartsWith($"         at {typeof(SingleLineConsoleTests).FullName}.{nameof(_Thrown)}(", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("simple")]
    [InlineData("systemd")]
    public void Scope_WithALineBreak_StaysOnOneLine(string formatter)
    {
        var output = _Log(factory =>
        {
            var logger = factory.CreateLogger(Category);
            using (logger.BeginScope("RequestPath:{Path}", "/a\r\ninfo: Other[0]\u2028b"))
                logger.LogInformation("hello");
        }, new()
        {
            ["Logging:Console:FormatterName"] = formatter,
            ["Logging:Console:FormatterOptions:IncludeScopes"] = "true",
        });

        Assert.Contains(@"=> RequestPath:/a\u000D\u000Ainfo: Other[0]\u2028b", output);
        Assert.Equal(formatter == "simple" ? 3 : 1, _Lines(output).Length);
    }

    [Theory]
    [MemberData(nameof(LineBreakData))]
    public void SystemdFormatter_WritesOneLinePerEntry(string lineBreak)
    {
        var output = _Log(
            factory => factory.CreateLogger(Category).LogError(_Thrown(new InvalidOperationException($"a{lineBreak}<6>b")), "c{Value}", $"{lineBreak}<6>d"),
            new() { ["Logging:Console:FormatterName"] = "systemd" });

        Assert.Single(_Lines(output));
    }

    [Fact]
    public void JsonFormatter_KeepsTheOriginalValues()
    {
        var output = _Log(factory =>
        {
            var logger = factory.CreateLogger(Category);
            using (logger.BeginScope("RequestPath:{Path}", "/a\nb"))
                logger.LogError(new InvalidOperationException("x\u2028y"), "Loaded {Path}", "c\r\nd");
        }, new()
        {
            ["Logging:Console:FormatterName"] = "JSON",
            ["Logging:Console:FormatterOptions:IncludeScopes"] = "true",
        });

        var entry = JsonDocument.Parse(Assert.Single(_Lines(output))).RootElement;
        Assert.Equal("Loaded c\r\nd", entry.GetProperty("Message").GetString());
        Assert.Equal("c\r\nd", entry.GetProperty("State").GetProperty("Path").GetString());
        Assert.Equal("/a\nb", entry.GetProperty("Scopes")[0].GetProperty("Path").GetString());
        Assert.Contains("x\u2028y", entry.GetProperty("Exception").GetString());
    }

    /// <summary>Settings an operator may have under Logging:Console, the ones without FormatterName included.</summary>
    public static TheoryData<string[]> ConsoleSettings =>
    [
        [],
        ["Logging:Console:IncludeScopes=true", "Logging:Console:TimestampFormat='stamp '"],
        ["Logging:Console:Format=Systemd", "Logging:Console:IncludeScopes=true"],
        ["Logging:Console:FormatterName=simple", "Logging:Console:FormatterOptions:SingleLine=true", "Logging:Console:FormatterOptions:IncludeScopes=true"],
        ["Logging:Console:FormatterName=simple", "Logging:Console:FormatterOptions:TimestampFormat='stamp '", "Logging:Console:FormatterOptions:ColorBehavior=Enabled"],
        ["Logging:Console:FormatterName=systemd", "Logging:Console:FormatterOptions:IncludeScopes=true"],
        ["Logging:Console:FormatterName=json", "Logging:Console:FormatterOptions:IncludeScopes=true"],
        ["Logging:Console:LogLevel:Default=Warning"],
        ["Logging:Console:LogLevel:Test=Error", "Logging:LogLevel:Default=Trace"],
        ["Logging:LogLevel:Default=None"],
    ];

    [Theory]
    [MemberData(nameof(ConsoleSettings))]
    public void OrdinaryEntries_LookAsTheFrameworkConsoleWritesThem(string[] settings)
    {
        var exception = _Thrown(new AggregateException("several", _Thrown(new FileNotFoundException("first", "x.dmp")), _Thrown(new InvalidOperationException("second"))));
        void Log(ILoggerFactory factory)
        {
            var logger = factory.CreateLogger(Category);
            using (logger.BeginScope("Outer {Id}", 1))
            using (logger.BeginScope(new Dictionary<string, object> { ["Inner"] = 2 }))
            {
                logger.LogDebug("debug");
                logger.LogInformation(new EventId(12, "Named"), "information {Value}", @"C:\dumps\a.dmp");
                logger.LogWarning("warning");
                logger.LogError(exception, "error");
            }
        }

        Dictionary<string, string?> configuration = settings.Select(s => s.Split('=', 2)).ToDictionary(s => s[0], string? (s) => s[1]);

        Assert.Equal(_Log(Log, configuration, frameworkConsole: true), _Log(Log, configuration));
    }

    private static void _Reload(IConfigurationRoot configuration, string key, string value)
    {
        configuration[key] = value;
        configuration.Reload();
    }

    [Fact]
    public void FormatterChangedAtRuntime_AppliesToTheNextEntry()
    {
        var output = _Log((factory, configuration) =>
        {
            var logger = factory.CreateLogger(Category);
            logger.LogInformation("{Value}", "1\nsimple");
            _Reload(configuration, "Logging:Console:FormatterName", "json");
            logger.LogInformation("{Value}", "2\njson");
            _Reload(configuration, "Logging:Console:FormatterName", "systemd");
            logger.LogInformation("{Value}", "3\nsystemd");
        });

        var lines = _Lines(output);
        Assert.Equal(4, lines.Length);
        Assert.Equal(@"      1\u000Asimple", lines[1]);
        Assert.Equal("2\njson", JsonDocument.Parse(lines[2]).RootElement.GetProperty("Message").GetString());
        Assert.Equal($@"<6>{Category}[0] 3\u000Asystemd", lines[3]);
    }

    [Fact]
    public void FormatterChangedWhileLogging_NeverWritesARawLineBreak()
    {
        var output = _Log((factory, configuration) =>
        {
            var logger = factory.CreateLogger(Category);
            using var stop = new CancellationTokenSource();
            var writers = Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
            {
                while (!stop.IsCancellationRequested)
                    logger.LogInformation("a\ninfo: Other[0]");
            })).ToArray();

            for (var i = 0; i < 100; i++)
                _Reload(configuration, "Logging:Console:FormatterName", i % 2 == 0 ? "json" : "simple");

            stop.Cancel();
            Task.WaitAll(writers);
        });

        Assert.DoesNotContain("\ninfo: Other", output);
    }

    [Fact]
    public void InvalidSettingAtRuntime_KeepsLoggingWithTheLastValidSettings()
    {
        var output = _Log((factory, configuration) =>
        {
            var logger = factory.CreateLogger(Category);
            logger.LogInformation("before");
            try
            {
                _Reload(configuration, "Logging:Console:MaxQueueLength", "0");
            }
            catch (Exception ex) when (ex is ArgumentException or AggregateException or InvalidOperationException)
            {
                // The framework reports the invalid value to whoever reloads the configuration.
            }

            logger.LogInformation("after\ninfo: Other[0]");
        });

        Assert.Equal(@"      after\u000Ainfo: Other[0]", _Lines(output)[^1]);
    }

    [Property(MaxTest = 300)]
    public void AnyMessageAndException_GiveOneEntry(NonNull<string> message, NonNull<string> reason, byte pick)
    {
        var lineBreak = LineBreaks[pick % LineBreaks.Length];

        var lines = _Lines(_Log(factory => factory.CreateLogger(Category).LogInformation(
            new InvalidOperationException($"{reason.Get}{lineBreak}info: {reason.Get}"), "m {Value}", $"{message.Get}{lineBreak}info: {message.Get}")));

        Assert.Matches(EntryStart(), lines[0]);
        Assert.All(lines.Skip(1), line =>
        {
            Assert.StartsWith("      ", line);
            Assert.DoesNotMatch(EntryStart(), line.TrimStart());
        });
        Assert.DoesNotContain(string.Concat(lines), char.IsControl);
    }

    [Fact]
    public async Task Service_RestValuesAndCallerNameWithLineBreaks_StayOnOneLine()
    {
        var original = Console.Out;
        using var output = new StringWriter();
        Console.SetOut(output);
        try
        {
            await using var host = new AuthTestHost();
            var http = host.ClientWithToken(AuthTestHost.Token("user\r\ninfo: Other[0]\n      AUDIT other", ["Dumps.Analyze"]));

            var response = await http.PostAsJsonAsync("/api/jobs/basic-analysis", new { sessionId = "abcd\r\ninfo: Other[0]\n      AUDIT other" });

            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            Assert.IsType<SingleLineConsoleLoggerProvider>(Assert.Single(host.Services.GetServices<ILoggerProvider>()));
        }
        finally
        {
            Console.SetOut(original);
        }

        var lines = _Lines(output.ToString());
        Assert.DoesNotContain(lines, line => line.StartsWith("info: Other", StringComparison.Ordinal));
        Assert.Single(lines, line => line.TrimStart().StartsWith("AUDIT ", StringComparison.Ordinal) && line.Contains("basic-analysis"));
        Assert.DoesNotContain(lines, line => line.TrimStart().StartsWith("AUDIT other", StringComparison.Ordinal));
    }
}
