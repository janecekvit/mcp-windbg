using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace DumpAnalysisService.Logging;

/// <summary>
/// The framework's console logger, given messages, scopes and exceptions whose line breaks and other
/// control characters are escaped (<see cref="LogText"/>), so one log call reads as one entry whatever its values hold.
/// Formatting stays with the framework, so everything under Logging:Console applies unchanged. It wraps
/// the provider rather than the formatters because the provider applies the settings without a
/// FormatterName (Logging:Console:IncludeScopes, TimestampFormat, …) to its own formatter types only.
/// The JSON formatter gets the original values: it escapes them itself.
/// </summary>
[ProviderAlias("Console")]
public sealed class SingleLineConsoleLoggerProvider : ILoggerProvider, ISupportExternalScope
{
    private readonly ConsoleLoggerProvider _console;
    private readonly IOptionsMonitor<ConsoleLoggerOptions> _options;

    public SingleLineConsoleLoggerProvider(ConsoleLoggerProvider console, IOptionsMonitor<ConsoleLoggerOptions> options)
    {
        _console = console;
        _options = options;
    }

    private bool _WritesJson =>
        string.Equals(_options.CurrentValue.FormatterName, ConsoleFormatterNames.Json, StringComparison.OrdinalIgnoreCase);

    public ILogger CreateLogger(string categoryName) => new Logger(this, _console.CreateLogger(categoryName));

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) =>
        _console.SetScopeProvider(new ScopeProvider(this, scopeProvider));

    public void Dispose()
    {
        // The container owns the console provider and disposes it, which flushes its queue.
    }

    private sealed class Logger(SingleLineConsoleLoggerProvider provider, ILogger console) : ILogger
    {
        public bool IsEnabled(LogLevel logLevel) => console.IsEnabled(logLevel);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => console.BeginScope(state);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (provider._WritesJson)
            {
                console.Log(logLevel, eventId, state, exception, formatter);
                return;
            }

            console.Log(logLevel, eventId, state,
                exception is null ? null : new EscapedException(exception),
                (entryState, _) => LogText.Escape(formatter(entryState, exception)));
        }
    }

    private sealed class ScopeProvider(SingleLineConsoleLoggerProvider provider, IExternalScopeProvider scopes) : IExternalScopeProvider
    {
        public void ForEachScope<TState>(Action<object?, TState> callback, TState state)
        {
            if (provider._WritesJson)
                scopes.ForEachScope(callback, state);
            else
                scopes.ForEachScope((scope, scopeState) => callback(LogText.Escape(scope?.ToString()), scopeState), state);
        }

        public IDisposable Push(object? state) => scopes.Push(state);
    }

    /// <summary>Stands in for the logged exception: the console formatters write its <see cref="ToString"/>.</summary>
    private sealed class EscapedException(Exception original) : Exception
    {
        public override string ToString() => LogText.EscapeException(original.ToString());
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
        builder.Services.TryAddSingleton<ConsoleLoggerProvider>();
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<ILoggerProvider, SingleLineConsoleLoggerProvider>());
        return builder;
    }
}
