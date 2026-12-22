using Kumo.Storage.EntityFramework;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Kumo.Storage.Sqlite;

/// <summary>SQLite has a single writer, so operations and transactions take turns.</summary>
internal sealed class SqliteStorageDialect(SqliteDatabaseOptions options) : IKumoStorageDialect, IDisposable
{
	private readonly SemaphoreSlim _gate = new(1, 1);

	public async ValueTask<IDisposable> AcquireAsync(CancellationToken cancellationToken)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		return new Release(_gate);
	}

	public async Task BeforeMigrateAsync(KumoDbContext context, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(context);

		// auto_vacuum only takes effect before the first table exists.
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

		// Pooled connections keep the file open (on Windows it cannot be moved or deleted) until cleared.
		if (options.ConnectionString is not null)
		{
			using var pooled = new SqliteConnection(options.ConnectionString);
			SqliteConnection.ClearPool(pooled);
		}
	}

	private sealed class Release(SemaphoreSlim gate) : IDisposable
	{
		public void Dispose() => gate.Release();
	}
}
