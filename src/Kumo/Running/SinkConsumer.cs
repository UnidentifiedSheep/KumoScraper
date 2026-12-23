using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Storage;
using Kumo.Pipelines;

namespace Kumo.Running;

/// <summary>A batch per write and per offset commit; written before the commit, so after a crash a batch may come again.</summary>
internal sealed class SinkConsumer<T>(SinkStep step, ISink<T> sink, ConsumerContext context)
	: JournalConsumer(step, context), ICompletingConsumer
{
	public object Sink => sink;

	protected override int ReadSize => step.BatchSize;

	public ValueTask CompleteAsync(Guid runId, CancellationToken cancellationToken)
		=> sink.CompleteAsync(new SinkCompletion(runId), cancellationToken);

	// On a skip the batch is split: one bad item must not take the rest of the batch with it.
	protected override async Task<bool> ConsumeBatchAsync(Guid runId, IReadOnlyList<JournalEntry> entries, CancellationToken cancellationToken)
	{
		if (entries.Count == 1)
			return await base.ConsumeBatchAsync(runId, entries, cancellationToken).ConfigureAwait(false);

		for (var attempt = 1; ; attempt++)
		{
			try
			{
				await WriteAsync(runId, entries, cancellationToken).ConfigureAwait(false);
				return true;
			}
			catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
			{
				var decision = await Context.Failures
					.DecideAsync(FailureKind.Entry, Step.Role, Name, runId, e, attempt, entries[0], items: entries.Count)
					.ConfigureAwait(false);
				switch (decision.Action)
				{
					case FailureAction.Retry:
						await Task.Delay(decision.Delay, Context.Time, cancellationToken).ConfigureAwait(false);
						break;
					case FailureAction.Skip:
						return await base.ConsumeBatchAsync(runId, entries, cancellationToken).ConfigureAwait(false);
					default:
						return false;
				}
			}
		}
	}

	protected override Task ConsumeAsync(Guid runId, JournalEntry entry, int attempt, CancellationToken cancellationToken)
		=> WriteAsync(runId, [entry], cancellationToken);

	private async Task WriteAsync(Guid runId, IReadOnlyList<JournalEntry> entries, CancellationToken cancellationToken)
	{
		var batch = new List<SinkItem<T>>(entries.Count);
		foreach (var entry in entries)
			batch.Add(new SinkItem<T>(await LoadAsync<T>(runId, entry, cancellationToken).ConfigureAwait(false), new ItemOrigin(runId, Source, entry.Seq)));

		try
		{
			await sink.WriteAsync(batch, cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			// Pages from a site's journal hold their bodies.
			foreach (var item in batch)
				(item.Item as IDisposable)?.Dispose();
		}

		// Once written, a stop must not cancel the commit: the batch would only be written again.
		var transaction = await Context.Store.BeginAsync(runId, CancellationToken.None).ConfigureAwait(false);
		await using (transaction.ConfigureAwait(false))
		{
			await CommitOffsetAsync(transaction, entries[^1], CancellationToken.None).ConfigureAwait(false);
			await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
		}
	}
}
