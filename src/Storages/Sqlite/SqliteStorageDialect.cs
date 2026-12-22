using Kumo.Storage.EntityFramework;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kumo.Storage.Sqlite;

/// <summary>SQLite has a single writer, so writes take turns; a file in WAL mode reads beside them.</summary>
internal sealed partial class SqliteStorageDialect(SqliteDatabaseOptions options, ILogger<SqliteStorageDialect>? logger = null)
	: IKumoStorageDialect, IDisposable
{
	private static readonly TimeSpan WarnAfter = TimeSpan.FromMinutes(1);

	private readonly SemaphoreSlim _gate = new(1, 1);
	private readonly ILogger _logger = logger ?? NullLogger<SqliteStorageDialect>.Instance;

	public async ValueTask<IDisposable> AcquireWriteAsync(CancellationToken cancellationToken)
	{
		// The gate is not reentrant: a write inside an open transaction would wait here forever, so say so.
		if (!await _gate.WaitAsync(WarnAfter, cancellationToken).ConfigureAwait(false))
		{
			LogLongWait(_logger, WarnAfter);
			await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		}

		return new Release(_gate);
	}

	// An in-memory database is one shared connection, which takes one command at a time.
	public ValueTask<IDisposable> AcquireReadAsync(CancellationToken cancellationToken)
		=> options.Connection is null ? ValueTask.FromResult<IDisposable>(NoLock.Instance) : AcquireWriteAsync(cancellationToken);

	public async Task BeforeMigrateAsync(KumoDbContext context, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(context);

		// auto_vacuum only applies before the first table exists.
		await context.Database.ExecuteSqlRawAsync("PRAGMA auto_vacuum = INCREMENTAL;", cancellationToken).ConfigureAwait(false);
		if (options.ConnectionString is not null)
			await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = WAL;", cancellationToken).ConfigureAwait(false);
	}

	public Task AfterDeleteAsync(KumoDbContext context, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(context);
		return context.Database.ExecuteSqlRawAsync("PRAGMA incremental_vacuum;", cancellationToken);
	}

	public void Dispose()
	{
		_gate.Dispose();

		// Pooled connections keep the file open until cleared.
		if (options.ConnectionString is not null)
		{
			using var pooled = new SqliteConnection(options.ConnectionString);
			SqliteConnection.ClearPool(pooled);
		}
	}

	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Waited {Wait} for the SQLite write lock; a long delete holds it, or a store write inside an open transaction waits for itself.")]
	private static partial void LogLongWait(ILogger logger, TimeSpan wait);

	private sealed class Release(SemaphoreSlim gate) : IDisposable
	{
		public void Dispose() => gate.Release();
	}

	private sealed class NoLock : IDisposable
	{
		public static readonly NoLock Instance = new();

		public void Dispose()
		{
		}
	}
}
