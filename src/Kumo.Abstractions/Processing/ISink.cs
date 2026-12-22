namespace Kumo.Abstractions.Processing;

/// <summary>Delivery is at-least-once: a batch may come again after a crash, with the same origins.</summary>
public interface ISink<T>
{
	ValueTask WriteAsync(IReadOnlyList<SinkItem<T>> batch, CancellationToken cancellationToken);

	/// <summary>The run finished well and every item is written; not called when it failed or was cancelled.</summary>
	ValueTask CompleteAsync(SinkCompletion completion, CancellationToken cancellationToken) => ValueTask.CompletedTask;
}
