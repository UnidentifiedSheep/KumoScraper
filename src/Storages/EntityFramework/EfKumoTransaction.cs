using Kumo.Abstractions.Http;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Storage.EntityFramework.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kumo.Storage.EntityFramework;

internal sealed class EfKumoTransaction(
	IDisposable access,
	KumoDbContext context,
	IDbContextTransaction transaction,
	Guid runId,
	RequestSerializer serializer,
	TypeRegistry types,
	TimeProvider time) : IKumoTransaction
{
	private bool _isCommitted;
	private bool _commitFailed;
	private bool _isDisposed;

	public async Task EnqueueAsync(string site, IEnumerable<NewRequest> requests, CancellationToken cancellationToken)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(site);
		ArgumentNullException.ThrowIfNull(requests);

		// Everything that can fail runs before the first write.
		var now = time.GetUtcNow();
		var entities = requests
			.Select(r => new RequestEntity(
				runId,
				site,
				serializer.Serialize(r.Request),
				RequestFingerprint.Compute(r.Request),
				r.Request.Priority,
				now,
				r.Parent,
				r.Depth,
				types.NameOf(r.Request.PageType)))
			.ToList();

		foreach (var entity in entities)
			await Queue.EnqueueAsync(context, entity, cancellationToken).ConfigureAwait(false);
	}

	public async Task AppendAsync(string stage, IEnumerable<NewJournalEntry> entries, CancellationToken cancellationToken)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(stage);
		ArgumentNullException.ThrowIfNull(entries);

		var items = entries.Select(e => new StageItemEntity(runId, stage, e)).ToList();
		foreach (var item in items)
			await Journal.AppendAsync(context, item, cancellationToken).ConfigureAwait(false);
	}

	public Task CompleteAsync(long requestId, CancellationToken cancellationToken)
		=> FinishAsync(requestId, RequestStatus.Done, null, cancellationToken);

	public async Task RetryAsync(long requestId, DateTimeOffset at, string reason, CancellationToken cancellationToken)
		=> EnsureUpdated(
			await Queue.RetryAsync(context, runId, requestId, at.UtcTicks, reason, cancellationToken).ConfigureAwait(false),
			requestId);

	public Task ReleaseAsync(long requestId, DateTimeOffset leasedUntil, CancellationToken cancellationToken)
		=> Queue.ReleaseAsync(context, runId, requestId, leasedUntil.UtcTicks, cancellationToken);

	public async Task BlockAsync(long requestId, DateTimeOffset at, string reason, CancellationToken cancellationToken)
		=> EnsureUpdated(
			await Queue.BlockAsync(context, runId, requestId, at.UtcTicks, reason, cancellationToken).ConfigureAwait(false),
			requestId);

	public async Task RequeueAsync(long requestId, DateTimeOffset at, string reason, CancellationToken cancellationToken)
		=> EnsureUpdated(
			await Queue.RequeueAsync(context, runId, requestId, at.UtcTicks, reason, cancellationToken).ConfigureAwait(false),
			requestId);

	public async Task RestartAsync(long requestId, DateTimeOffset at, CancellationToken cancellationToken)
		=> EnsureUpdated(await Queue.RestartAsync(context, runId, requestId, at.UtcTicks, cancellationToken).ConfigureAwait(false), requestId);

	public Task RejectAsync(long requestId, string reason, CancellationToken cancellationToken)
		=> FinishAsync(requestId, RequestStatus.Rejected, reason, cancellationToken);

	public Task FailAsync(long requestId, string reason, CancellationToken cancellationToken)
		=> FinishAsync(requestId, RequestStatus.Failed, reason, cancellationToken);

	public async Task RecordFailureAsync(NewFailure failure, CancellationToken cancellationToken)
	{
		context.Failures.Add(new FailureEntity(runId, failure, time.GetUtcNow()));
		await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
	}

	public async Task<bool> ChangeRunStatusAsync(RunStatus expected, RunStatus status, CancellationToken cancellationToken)
	{
		var finishedAt = RunEntity.FinishedAtFor(status, time.GetUtcNow());
		var changed = await context.Runs
			.Where(r => r.Id == runId && r.Status == expected)
			.ExecuteUpdateAsync(
				s => s.SetProperty(r => r.Status, status).SetProperty(r => r.FinishedAt, finishedAt).SetProperty(r => r.Incompatible, false),
				cancellationToken)
			.ConfigureAwait(false);
		return changed > 0;
	}

	public async Task ResetStepAsync(string stepName, CancellationToken cancellationToken)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(stepName);

		await context.StageItems.Where(i => i.RunId == runId && i.Stage == stepName).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
		await context.StageOffsets.Where(o => o.RunId == runId && o.Consumer == stepName).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
		await context.Failures.Where(f => f.RunId == runId && f.Stage == stepName).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
	}

	public async Task SetDefinitionAsync(string definition, CancellationToken cancellationToken)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(definition);

		await context.Runs
			.Where(r => r.Id == runId)
			.ExecuteUpdateAsync(s => s.SetProperty(r => r.Definition, definition), cancellationToken)
			.ConfigureAwait(false);
	}

	public Task CommitOffsetAsync(string consumer, int partition, long seq, CancellationToken cancellationToken)
		=> Journal.CommitOffsetAsync(context, new StageOffsetEntity(runId, consumer, partition, seq), cancellationToken);

	public async Task CommitAsync(CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_isDisposed, this);

		try
		{
			await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
			_isCommitted = true;
		}
		catch
		{
			_commitFailed = true;
			throw;
		}
	}

	public async ValueTask DisposeAsync()
	{
		if (_isDisposed)
			return;

		_isDisposed = true;
		try
		{
			if (!_isCommitted)
				await RollbackAsync().ConfigureAwait(false);

			await transaction.DisposeAsync().ConfigureAwait(false);
			await context.DisposeAsync().ConfigureAwait(false);
		}
		finally
		{
			access.Dispose();
		}
	}

	// After a failed commit its error is the one that matters.
	private async Task RollbackAsync()
	{
		try
		{
			await transaction.RollbackAsync().ConfigureAwait(false);
		}
		catch (Exception) when (_commitFailed)
		{
		}
	}

	private async Task FinishAsync(long requestId, RequestStatus status, string? reason, CancellationToken cancellationToken)
		=> EnsureUpdated(
			await Queue.FinishAsync(context, runId, requestId, status, reason, cancellationToken).ConfigureAwait(false),
			requestId);

	private void EnsureUpdated(int updated, long requestId)
	{
		if (updated == 0)
			throw new InvalidOperationException($"Request {requestId} does not exist in run '{runId}' or is already finished.");
	}
}
