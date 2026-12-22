namespace Kumo.Running;

/// <summary>A consumer whose sink hears when the run finished well.</summary>
internal interface ICompletingConsumer
{
	object Sink { get; }

	ValueTask CompleteAsync(Guid runId, CancellationToken cancellationToken);
}
