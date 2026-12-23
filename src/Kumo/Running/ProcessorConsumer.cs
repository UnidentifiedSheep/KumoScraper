using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Storage;
using Kumo.Pipelines;

namespace Kumo.Running;

/// <summary>Pages or items in, items out to its own journal.</summary>
internal sealed class ProcessorConsumer<TInput, TOutput>(
	ProcessStep step,
	IProcessor<TInput, TOutput> processor,
	ConsumerContext context) : JournalConsumer(step, context)
{
	protected override async Task ConsumeAsync(Guid runId, JournalEntry entry, int attempt, CancellationToken cancellationToken)
	{
		var input = await LoadAsync<TInput>(runId, entry, cancellationToken).ConfigureAwait(false);
		try
		{
			var outputs = await Process(processor, input, runId, entry, attempt, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
			var entries = outputs.Select(o => Context.Payloads.ToEntry(o!, From(entry))).ToList();

			var transaction = await Context.Store.BeginAsync(runId, cancellationToken).ConfigureAwait(false);
			await using (transaction.ConfigureAwait(false))
			{
				await transaction.AppendAsync(Name, entries, cancellationToken).ConfigureAwait(false);
				await CommitOffsetAsync(transaction, entry, cancellationToken).ConfigureAwait(false);
				await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
			}
		}
		finally
		{
			(input as IDisposable)?.Dispose();
		}
	}
}
