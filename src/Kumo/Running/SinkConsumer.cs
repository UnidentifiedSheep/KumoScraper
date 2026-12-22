using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Storage;
using Kumo.Pipelines;

namespace Kumo.Running;

/// <summary>Writes before committing the offset: after a crash an item may be written again.</summary>
internal sealed class SinkConsumer<T>(SinkStep step, ISink<T> sink, ConsumerContext context) : JournalConsumer(step, context)
{
	protected override async Task ConsumeAsync(Guid runId, JournalEntry entry, CancellationToken cancellationToken)
	{
		var item = await LoadAsync<T>(runId, entry, cancellationToken).ConfigureAwait(false);
		await sink.WriteAsync(item, cancellationToken).ConfigureAwait(false);

		// Once written, a stop must not cancel the commit: the item would only be written again.
		var transaction = await Context.Store.BeginAsync(runId, CancellationToken.None).ConfigureAwait(false);
		await using (transaction.ConfigureAwait(false))
		{
			await CommitOffsetAsync(transaction, entry, CancellationToken.None).ConfigureAwait(false);
			await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
		}
	}
}
