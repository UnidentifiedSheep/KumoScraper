using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Kumo.Tests.Testing;

/// <summary>Every message at every level, with its level and category.</summary>
internal sealed class LogCollector : ILoggerProvider
{
	private readonly ConcurrentQueue<(LogLevel Level, string Category, string Message)> _entries = new();

	public IReadOnlyList<(LogLevel Level, string Category, string Message)> Entries => [.. _entries];

	public IReadOnlyList<string> Messages => [.. _entries.Select(e => e.Message)];

	public ILogger CreateLogger(string categoryName) => new Collector(_entries, categoryName);

	public void Dispose()
	{
	}

	private sealed class Collector(ConcurrentQueue<(LogLevel, string, string)> entries, string category) : ILogger
	{
		public IDisposable? BeginScope<TState>(TState state)
			where TState : notnull
			=> null;

		public bool IsEnabled(LogLevel logLevel) => true;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
			=> entries.Enqueue((logLevel, category, formatter(state, exception)));
	}
}
