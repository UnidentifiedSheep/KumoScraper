using Kumo.Abstractions.Processing;

namespace Kumo.Sinks;

/// <summary>For a sink that writes one item at a time; a batch is written item by item.</summary>
public abstract class ItemSink<T> : ISink<T>
{
	public async ValueTask WriteAsync(IReadOnlyList<SinkItem<T>> batch, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(batch);

		foreach (var (item, origin) in batch)
			await WriteAsync(item, origin, cancellationToken).ConfigureAwait(false);
	}

	public virtual ValueTask CompleteAsync(SinkCompletion completion, CancellationToken cancellationToken) => ValueTask.CompletedTask;

	protected abstract ValueTask WriteAsync(T item, ItemOrigin origin, CancellationToken cancellationToken);
}
