using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace DumpAnalysisService.Logging;

/// <summary>
/// The framework's console logger, given messages, scopes and exceptions whose line breaks and other
/// control characters are escaped (<see cref="LogText"/>), so one log call reads as one entry whatever its values hold.
/// Formatting stays with the framework, so everything under Logging:Console applies unchanged. It wraps
/// the provider rather than the line-based formatters because the provider applies the settings without a
/// FormatterName (Logging:Console:IncludeScopes, TimestampFormat, …) to its own formatter types only.
/// The JSON formatter escapes values itself, so <see cref="OriginalValuesFormatter"/> hands it the original ones.
/// </summary>
[ProviderAlias("Console")]
public sealed class SingleLineConsoleLoggerProvider : ILoggerProvider, ISupportExternalScope
{
    private readonly ConsoleLoggerProvider _console;

    public SingleLineConsoleLoggerProvider(ConsoleLoggerProvider console) => _console = console;

    public ILogger CreateLogger(string categoryName) => new Logger(_console.CreateLogger(categoryName));

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) =>
        _console.SetScopeProvider(new EscapedScopes(scopeProvider));

    public void Dispose()
    {
        // The container owns the console provider and disposes it, which flushes its queue.
    }

    /// <summary>The framework's console provider with the JSON formatter wrapped.</summary>
    internal static ConsoleLoggerProvider CreateConsole(IServiceProvider services) => new(
        services.GetRequiredService<IOptionsMonitor<ConsoleLoggerOptions>>(),
        services.GetServices<ConsoleFormatter>().Select(formatter =>
            formatter.Name == ConsoleFormatterNames.Json ? new OriginalValuesFormatter(formatter) : formatter));

    private sealed class Logger(ILogger console) : ILogger
    {
        public bool IsEnabled(LogLevel logLevel) => console.IsEnabled(logLevel);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => console.BeginScope(state);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            console.Log(logLevel, eventId, state,
                exception is null ? null : new EscapedException(exception),
                new EscapedMessage<TState>(formatter, exception).Format);
    }

    /// <summary>The message formatter of one entry; it keeps the original formatter and exception.</summary>
    private sealed class EscapedMessage<TState>(Func<TState, Exception?, string> formatter, Exception? exception)
    {
        public Func<TState, Exception?, string> Formatter => formatter;

        public Exception? Exception => exception;

        public string Format(TState state, Exception? escapedException) => LogText.Escape(formatter(state, exception));
    }

    /// <summary>Stands in for the logged exception: the console formatters write its <see cref="ToString"/>.</summary>
    private sealed class EscapedException(Exception original) : Exception
    {
        public override string ToString() => LogText.EscapeException(original.ToString());
    }

    private sealed class EscapedScopes(IExternalScopeProvider scopes) : IExternalScopeProvider
    {
        public IExternalScopeProvider Original => scopes;

        public void ForEachScope<TState>(Action<object?, TState> callback, TState state) =>
            scopes.ForEachScope((scope, scopeState) => callback(LogText.Escape(scope?.ToString()), scopeState), state);

        public IDisposable Push(object? state) => scopes.Push(state);
    }

    /// <summary>
    /// Gives the wrapped formatter the entry as it was logged. The choice belongs to the formatter that
    /// writes the entry: the configured formatter can change between the log call and the write.
    /// </summary>
    private sealed class OriginalValuesFormatter(ConsoleFormatter formatter) : ConsoleFormatter(formatter.Name)
    {
        public override void Write<TState>(in LogEntry<TState> logEntry, IExternalScopeProvider? scopeProvider, TextWriter textWriter)
        {
            var scopes = scopeProvider is EscapedScopes escaped ? escaped.Original : scopeProvider;
            if (logEntry.Formatter.Target is EscapedMessage<TState> message)
            {
                var original = new LogEntry<TState>(logEntry.LogLevel, logEntry.Category, logEntry.EventId, logEntry.State, message.Exception, message.Formatter);
                formatter.Write(in original, scopes, textWriter);
            }
            else
            {
                formatter.Write(in logEntry, scopes, textWriter);
            }
        }
    }
}

public static class SingleLineConsoleLoggingBuilderExtensions
{
    /// <summary>AddConsole, with every entry's values escaped by <see cref="SingleLineConsoleLoggerProvider"/>.</summary>
    public static ILoggingBuilder AddSingleLineConsole(this ILoggingBuilder builder)
    {
        builder.AddConsole();

        var console = builder.Services.Single(service =>
            service.ServiceType == typeof(ILoggerProvider) && service.ImplementationType == typeof(ConsoleLoggerProvider));
        builder.Services.Remove(console);
        builder.Services.TryAddSingleton(SingleLineConsoleLoggerProvider.CreateConsole);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<ILoggerProvider, SingleLineConsoleLoggerProvider>());
        return builder;
    }
}
