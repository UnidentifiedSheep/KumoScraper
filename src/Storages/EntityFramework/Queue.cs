using Kumo.Abstractions.Storage;
using Kumo.Storage.EntityFramework.Entities;
using Microsoft.EntityFrameworkCore;

namespace Kumo.Storage.EntityFramework;

/// <summary>
/// The request state machine: <c>Pending → Leased → Done | Rejected | Failed</c>, retry back to <c>Pending</c>.
/// Hot operations are single SQL statements; quoted identifiers keep them portable between providers.
/// </summary>
internal static class Queue
{
	private const int Pending = (int)RequestStatus.Pending;
	private const int Leased = (int)RequestStatus.Leased;

	/// <summary>Skipped when the site already has a request with the same fingerprint in this run.</summary>
	public static Task EnqueueAsync(KumoDbContext context, RequestEntity request, CancellationToken cancellationToken)
		=> context.Database.ExecuteSqlAsync(
			$"""
			INSERT INTO "Requests" ("RunId", "Site", "Request", "Fingerprint", "Priority", "Status", "Attempts", "Blocks", "NextAttemptAt", "ParentStage", "ParentSeq")
			VALUES ({request.RunId}, {request.Site}, {request.Request}, {request.Fingerprint}, {request.Priority}, {(int)request.Status},
				{request.Attempts}, {request.Blocks}, {request.NextAttemptAt}, {request.ParentStage}, {request.ParentSeq})
			ON CONFLICT ("RunId", "Site", "Fingerprint") DO NOTHING
			""",
			cancellationToken);

	/// <summary>
	/// Due pending requests by priority, then FIFO. Expired leases go back to pending first, in a separate
	/// statement: one condition per statement lets both use the queue index instead of scanning the site.
	/// </summary>
	public static async Task<List<RequestEntity>> LeaseAsync(
		KumoDbContext context,
		Guid runId,
		string site,
		int max,
		long now,
		long until,
		CancellationToken cancellationToken)
	{
		var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
		await using (transaction.ConfigureAwait(false))
		{
			await context.Database.ExecuteSqlAsync(
					$"""
					UPDATE "Requests" SET "Status" = {Pending}, "LeasedUntil" = NULL
					WHERE "RunId" = {runId} AND "Site" = {site} AND "Status" = {Leased} AND "LeasedUntil" <= {now}
					""",
					cancellationToken)
				.ConfigureAwait(false);

			var leased = await context.Requests
				.FromSql(
					$"""
					UPDATE "Requests" SET "Status" = {Leased}, "LeasedUntil" = {until}, "Attempts" = "Attempts" + 1
					WHERE "Id" IN (
						SELECT "Id" FROM "Requests"
						WHERE "RunId" = {runId} AND "Site" = {site} AND "Status" = {Pending} AND "NextAttemptAt" <= {now}
						ORDER BY "Priority" DESC, "Id"
						LIMIT {max})
					RETURNING *
					""")
				.AsNoTracking()
				.ToListAsync(cancellationToken)
				.ConfigureAwait(false);

			await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

			// RETURNING does not keep the order of the subquery.
			return [.. leased.OrderByDescending(r => r.Priority).ThenBy(r => r.Id)];
		}
	}

	public static Task<int> FinishAsync(
		KumoDbContext context,
		Guid runId,
		long requestId,
		RequestStatus status,
		string? reason,
		CancellationToken cancellationToken)
		=> Active(context, runId, requestId).ExecuteUpdateAsync(
			s => s
				.SetProperty(r => r.Status, status)
				.SetProperty(r => r.LeasedUntil, (long?)null)
				.SetProperty(r => r.LastError, r => reason ?? r.LastError),
			cancellationToken);

	public static Task<int> RetryAsync(
		KumoDbContext context,
		Guid runId,
		long requestId,
		long at,
		string reason,
		CancellationToken cancellationToken)
		=> Active(context, runId, requestId).ExecuteUpdateAsync(
			s => s
				.SetProperty(r => r.Status, RequestStatus.Pending)
				.SetProperty(r => r.NextAttemptAt, at)
				.SetProperty(r => r.LeasedUntil, (long?)null)
				.SetProperty(r => r.LastError, reason),
			cancellationToken);

	/// <summary>Only the lease that was given out: after it expired the request may belong to someone else.</summary>
	public static Task<int> ReleaseAsync(
		KumoDbContext context,
		Guid runId,
		long requestId,
		long leasedUntil,
		CancellationToken cancellationToken)
		=> context.Requests
			.Where(r => r.Id == requestId && r.RunId == runId && r.Status == RequestStatus.Leased && r.LeasedUntil == leasedUntil)
			.ExecuteUpdateAsync(
				s => s
					.SetProperty(r => r.Status, RequestStatus.Pending)
					.SetProperty(r => r.LeasedUntil, (long?)null)
					.SetProperty(r => r.Attempts, r => r.Attempts > 0 ? r.Attempts - 1 : 0),
				cancellationToken);

	/// <summary>Like a retry, but the lease's attempt is given back and a block is counted instead.</summary>
	public static Task<int> BlockAsync(
		KumoDbContext context,
		Guid runId,
		long requestId,
		long at,
		string reason,
		CancellationToken cancellationToken)
		=> Active(context, runId, requestId).ExecuteUpdateAsync(
			s => s
				.SetProperty(r => r.Status, RequestStatus.Pending)
				.SetProperty(r => r.NextAttemptAt, at)
				.SetProperty(r => r.LeasedUntil, (long?)null)
				.SetProperty(r => r.LastError, reason)
				.SetProperty(r => r.Attempts, r => r.Attempts > 0 ? r.Attempts - 1 : 0)
				.SetProperty(r => r.Blocks, r => r.Blocks + 1),
			cancellationToken);

	/// <summary>Only pending and leased requests can change; finished ones are final.</summary>
	private static IQueryable<RequestEntity> Active(KumoDbContext context, Guid runId, long requestId)
		=> context.Requests.Where(r => r.Id == requestId
			&& r.RunId == runId
			&& (r.Status == RequestStatus.Pending || r.Status == RequestStatus.Leased));
}
