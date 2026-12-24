using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Storage.EntityFramework.Entities;
using Microsoft.EntityFrameworkCore;

namespace Kumo.Storage.EntityFramework;

public sealed class EfKumoStore(
	IDbContextFactory<KumoDbContext> contexts,
	IKumoStorageDialect dialect,
	TypeRegistry types,
	TimeProvider time) : IKumoStore
{
	private readonly RequestSerializer _requests = new(types);

	public Task<RunInfo> CreateRunAsync(string pipeline, string? definition, CancellationToken cancellationToken)
	{
		var run = new RunEntity(pipeline, time.GetUtcNow(), definition);

		return UseForWriteAsync(async context =>
		{
			context.Runs.Add(run);
			await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
			return run.ToInfo();
		}, cancellationToken);
	}

	public Task<RunInfo?> GetRunAsync(Guid runId, CancellationToken cancellationToken)
		=> UseForReadAsync(async context =>
			(await context.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId, cancellationToken).ConfigureAwait(false))
				?.ToInfo(),
			cancellationToken);

	public Task<RunInfo?> FindUnfinishedRunAsync(string pipeline, CancellationToken cancellationToken)
		=> UseForReadAsync(async context =>
			(await context.Runs
				.AsNoTracking()
				.Where(r => r.Pipeline == pipeline && r.Status == RunStatus.Running)
				.OrderByDescending(r => r.StartedAt)
				.FirstOrDefaultAsync(cancellationToken)
				.ConfigureAwait(false))
				?.ToInfo(),
			cancellationToken);

	public Task<IReadOnlyList<RunInfo>> ListRunsAsync(string pipeline, CancellationToken cancellationToken)
		=> UseForReadAsync<IReadOnlyList<RunInfo>>(async context =>
			[
				.. (await context.Runs
					.AsNoTracking()
					.Where(r => r.Pipeline == pipeline)
					.OrderByDescending(r => r.StartedAt)
					.ToListAsync(cancellationToken)
					.ConfigureAwait(false))
					.Select(r => r.ToInfo()),
			],
			cancellationToken);

	public Task SetRunStatusAsync(Guid runId, RunStatus status, CancellationToken cancellationToken)
	{
		var finishedAt = RunEntity.FinishedAtFor(status, time.GetUtcNow());

		return UpdateRunAsync(
			runId,
			runs => runs.ExecuteUpdateAsync(
				s => s.SetProperty(r => r.Status, status).SetProperty(r => r.FinishedAt, finishedAt),
				cancellationToken),
			cancellationToken);
	}

	public Task SetPinnedAsync(Guid runId, bool pinned, CancellationToken cancellationToken)
		=> UpdateRunAsync(
			runId,
			runs => runs.ExecuteUpdateAsync(s => s.SetProperty(r => r.Pinned, pinned), cancellationToken),
			cancellationToken);

	public Task MarkIncompatibleAsync(Guid runId, CancellationToken cancellationToken)
		=> UpdateRunAsync(
			runId,
			runs => runs.ExecuteUpdateAsync(s => s.SetProperty(r => r.Incompatible, true), cancellationToken),
			cancellationToken);

	/// <summary>In batches, each in its own turn at the writer, so a big run does not stall the runs that write meanwhile.</summary>
	public async Task DeleteRunAsync(Guid runId, CancellationToken cancellationToken)
	{
		await DeleteInBatchesAsync(c => c.RawBodies.Where(b => b.RunId == runId), cancellationToken).ConfigureAwait(false);
		await DeleteInBatchesAsync(c => c.StageItems.Where(i => i.RunId == runId), cancellationToken).ConfigureAwait(false);
		await DeleteInBatchesAsync(c => c.Requests.Where(r => r.RunId == runId), cancellationToken).ConfigureAwait(false);
		await DeleteInBatchesAsync(c => c.Failures.Where(f => f.RunId == runId), cancellationToken).ConfigureAwait(false);

		// What is left is small: offsets, and the run itself.
		await UseForWriteAsync(async context =>
		{
			await context.Runs.Where(r => r.Id == runId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
			await dialect.AfterDeleteAsync(context, cancellationToken).ConfigureAwait(false);
			return 0;
		}, cancellationToken).ConfigureAwait(false);
	}

	public Task<IReadOnlyList<QueuedRequest>> LeaseAsync(
		Guid runId,
		string site,
		int max,
		TimeSpan leaseFor,
		CancellationToken cancellationToken)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max);

		var now = time.GetUtcNow().UtcTicks;

		return UseForWriteAsync<IReadOnlyList<QueuedRequest>>(async context =>
			[
				.. (await Queue.LeaseAsync(context, runId, site, max, now, now + leaseFor.Ticks, cancellationToken).ConfigureAwait(false))
					.Select(r => r.ToQueued(_requests)),
			],
			cancellationToken);
	}

	public Task<QueueCounts> CountAsync(Guid runId, string site, CancellationToken cancellationToken)
		=> UseForReadAsync(async context =>
		{
			var counts = await context.Requests
				.Where(r => r.RunId == runId && r.Site == site)
				.GroupBy(r => r.Status)
				.Select(g => new { Status = g.Key, Count = g.Count() })
				.ToDictionaryAsync(g => g.Status, g => g.Count, cancellationToken)
				.ConfigureAwait(false);

			int Count(RequestStatus status) => counts.GetValueOrDefault(status);

			var now = time.GetUtcNow().UtcTicks;
			var waiting = await context.Requests
				.Where(r => r.RunId == runId && r.Site == site && r.Status == RequestStatus.Pending && r.NextAttemptAt > now)
				.GroupBy(_ => 1)
				.Select(g => new { Count = g.Count(), Soonest = g.Min(r => r.NextAttemptAt) })
				.FirstOrDefaultAsync(cancellationToken)
				.ConfigureAwait(false);

			return new QueueCounts(
				Count(RequestStatus.Pending),
				Count(RequestStatus.Leased),
				Count(RequestStatus.Done),
				Count(RequestStatus.Rejected),
				Count(RequestStatus.Failed),
				waiting?.Count ?? 0,
				waiting is null ? null : Ticks.ToTime(waiting.Soonest));
		}, cancellationToken);

	public Task<IReadOnlyDictionary<string, QueueCounts>> CountByPageTypeAsync(Guid runId, string site, CancellationToken cancellationToken)
		=> UseForReadAsync<IReadOnlyDictionary<string, QueueCounts>>(async context =>
		{
			var counts = await context.Requests
				.Where(r => r.RunId == runId && r.Site == site)
				.GroupBy(r => new { r.PageType, r.Status })
				.Select(g => new { g.Key.PageType, g.Key.Status, Count = g.Count() })
				.ToListAsync(cancellationToken)
				.ConfigureAwait(false);

			return counts
				.GroupBy(c => c.PageType, StringComparer.Ordinal)
				.ToDictionary(
					g => g.Key,
					g =>
					{
						int Count(RequestStatus status) => g.Where(c => c.Status == status).Sum(c => c.Count);
						return new QueueCounts(
							Count(RequestStatus.Pending),
							Count(RequestStatus.Leased),
							Count(RequestStatus.Done),
							Count(RequestStatus.Rejected),
							Count(RequestStatus.Failed));
					},
					StringComparer.Ordinal);
		}, cancellationToken);

	public Task<IReadOnlyList<ReasonCount>> CountReasonsAsync(Guid runId, string site, int limit, CancellationToken cancellationToken)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

		return UseForReadAsync<IReadOnlyList<ReasonCount>>(async context =>
		{
			var now = time.GetUtcNow().UtcTicks;
			var counts = await context.Requests
				.Where(r => r.RunId == runId && r.Site == site && r.LastError != null
					&& (r.Status == RequestStatus.Rejected || r.Status == RequestStatus.Failed || (r.Status == RequestStatus.Pending && r.NextAttemptAt > now)))
				.GroupBy(r => new { r.Status, r.LastError })
				.Select(g => new { g.Key.Status, g.Key.LastError, Count = g.Count() })
				.OrderByDescending(g => g.Count)
				.Take(limit)
				.ToListAsync(cancellationToken)
				.ConfigureAwait(false);

			return [.. counts.Select(c => new ReasonCount(c.Status, c.LastError!, c.Count))];
		}, cancellationToken);
	}

	public Task<IReadOnlyList<QueuedRequest>> ListRequestsAsync(
		Guid runId,
		string site,
		RequestStatus status,
		int limit,
		CancellationToken cancellationToken)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

		return UseForReadAsync<IReadOnlyList<QueuedRequest>>(async context =>
			[
				.. (await context.Requests
					.AsNoTracking()
					.Where(r => r.RunId == runId && r.Site == site && r.Status == status)
					.OrderBy(r => r.Id)
					.Take(limit)
					.ToListAsync(cancellationToken)
					.ConfigureAwait(false))
					.Select(r => r.ToQueued(_requests)),
			],
			cancellationToken);
	}

	public Task<IReadOnlyList<JournalEntry>> ReadAsync(
		Guid runId,
		string stage,
		long afterSeq,
		int limit,
		Partition partition,
		CancellationToken cancellationToken)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

		return UseForReadAsync<IReadOnlyList<JournalEntry>>(async context =>
			[
				.. (await context.StageItems
					.AsNoTracking()
					.Where(i => i.RunId == runId && i.Stage == stage && i.Seq > afterSeq)
					.Where(i => i.Seq % partition.Count == partition.Index)
					.OrderBy(i => i.Seq)
					.Take(limit)
					.ToListAsync(cancellationToken)
					.ConfigureAwait(false))
					.Select(i => i.ToEntry()),
			],
			cancellationToken);
	}

	public Task<long> LastSeqAsync(Guid runId, string stage, CancellationToken cancellationToken)
		=> UseForReadAsync(async context => await context.StageItems
			.Where(i => i.RunId == runId && i.Stage == stage)
			.MaxAsync(i => (long?)i.Seq, cancellationToken)
			.ConfigureAwait(false) ?? 0,
			cancellationToken);

	public Task<long> GetOffsetAsync(Guid runId, string consumer, int partition, CancellationToken cancellationToken)
		=> UseForReadAsync(async context => await context.StageOffsets
			.Where(o => o.RunId == runId && o.Consumer == consumer && o.Partition == partition)
			.Select(o => (long?)o.LastSeq)
			.FirstOrDefaultAsync(cancellationToken)
			.ConfigureAwait(false) ?? 0,
			cancellationToken);

	public Task<IReadOnlyDictionary<int, long>> GetOffsetsAsync(Guid runId, string consumer, CancellationToken cancellationToken)
		=> UseForReadAsync<IReadOnlyDictionary<int, long>>(async context =>
			await context.StageOffsets
				.AsNoTracking()
				.Where(o => o.RunId == runId && o.Consumer == consumer)
				.ToDictionaryAsync(o => o.Partition, o => o.LastSeq, cancellationToken)
				.ConfigureAwait(false),
			cancellationToken);

	public Task<IReadOnlyList<FailureCount>> CountFailuresAsync(Guid runId, CancellationToken cancellationToken)
		=> UseForReadAsync<IReadOnlyList<FailureCount>>(async context =>
			[
				.. (await context.Failures
					.AsNoTracking()
					.Where(f => f.RunId == runId)
					.GroupBy(f => new { f.Stage, f.Kind, f.Action })
					.Select(g => new { g.Key.Stage, g.Key.Kind, g.Key.Action, Count = g.Count() })
					.ToListAsync(cancellationToken)
					.ConfigureAwait(false))
					.Select(g => new FailureCount(g.Stage, g.Kind, g.Action, g.Count)),
			],
			cancellationToken);

	public Task<IReadOnlyList<FailureRecord>> ListFailuresAsync(Guid runId, int limit, CancellationToken cancellationToken)
		=> UseForReadAsync<IReadOnlyList<FailureRecord>>(async context =>
			[
				.. (await context.Failures
					.AsNoTracking()
					.Where(f => f.RunId == runId)
					.OrderBy(f => f.Id)
					.Take(limit)
					.ToListAsync(cancellationToken)
					.ConfigureAwait(false))
					.Select(f => f.ToRecord()),
			],
			cancellationToken);

	public Task<DateTimeOffset?> GetRetentionCheckAsync(string pipeline, CancellationToken cancellationToken)
		=> UseForReadAsync(async context => Ticks.ToTime(
				await context.RetentionChecks
					.Where(c => c.Pipeline == pipeline)
					.Select(c => (long?)c.CheckedAt)
					.FirstOrDefaultAsync(cancellationToken)
					.ConfigureAwait(false)),
			cancellationToken);

	public Task SetRetentionCheckAsync(string pipeline, DateTimeOffset checkedAt, CancellationToken cancellationToken)
	{
		var check = new RetentionCheckEntity(pipeline, checkedAt);
		return UseForWriteAsync(
			context => context.Database.ExecuteSqlAsync(
				$"""
				INSERT INTO "RetentionChecks" ("Pipeline", "CheckedAt") VALUES ({check.Pipeline}, {check.CheckedAt})
				ON CONFLICT ("Pipeline") DO UPDATE SET "CheckedAt" = excluded."CheckedAt"
				""",
				cancellationToken),
			cancellationToken);
	}

	public async Task<IKumoTransaction> BeginAsync(Guid runId, CancellationToken cancellationToken)
	{
		var access = await dialect.AcquireWriteAsync(cancellationToken).ConfigureAwait(false);
		KumoDbContext? context = null;
		try
		{
			context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
			var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
			return new EfKumoTransaction(access, context, transaction, runId, _requests, types, time);
		}
		catch
		{
			if (context is not null)
				await context.DisposeAsync().ConfigureAwait(false);

			access.Dispose();
			throw;
		}
	}

	private async Task UpdateRunAsync(
		Guid runId,
		Func<IQueryable<RunEntity>, Task<int>> update,
		CancellationToken cancellationToken)
	{
		var updated = await UseForWriteAsync(context => update(context.Runs.Where(r => r.Id == runId)), cancellationToken)
			.ConfigureAwait(false);

		if (updated == 0)
			throw new InvalidOperationException($"Run '{runId}' does not exist.");
	}

	private async Task DeleteInBatchesAsync<TEntity>(Func<KumoDbContext, IQueryable<TEntity>> rows, CancellationToken cancellationToken)
	{
		const int Batch = 1000;
		int deleted;
		do
		{
			deleted = await UseForWriteAsync(context => rows(context).Take(Batch).ExecuteDeleteAsync(cancellationToken), cancellationToken)
				.ConfigureAwait(false);
		}
		while (deleted == Batch);
	}

	private async Task<T> UseForReadAsync<T>(Func<KumoDbContext, Task<T>> action, CancellationToken cancellationToken)
	{
		using (await dialect.AcquireReadAsync(cancellationToken).ConfigureAwait(false))
			return await UseAsync(action, cancellationToken).ConfigureAwait(false);
	}

	private async Task<T> UseForWriteAsync<T>(Func<KumoDbContext, Task<T>> action, CancellationToken cancellationToken)
	{
		using (await dialect.AcquireWriteAsync(cancellationToken).ConfigureAwait(false))
			return await UseAsync(action, cancellationToken).ConfigureAwait(false);
	}

	private async Task<T> UseAsync<T>(Func<KumoDbContext, Task<T>> action, CancellationToken cancellationToken)
	{
		var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
		await using (context.ConfigureAwait(false))
			return await action(context).ConfigureAwait(false);
	}
}
