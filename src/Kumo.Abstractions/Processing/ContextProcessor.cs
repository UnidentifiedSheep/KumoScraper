namespace Kumo.Abstractions.Processing;

/// <summary>A processor (or navigator) that also gets where its input came from, e.g. for idempotent calls to other services.</summary>
public abstract class ContextProcessor<TInput, TOutput> : IProcessor<TInput, TOutput>
{
	public abstract IAsyncEnumerable<TOutput> ProcessAsync(TInput input, ProcessContext context, CancellationToken cancellationToken);

	// A pipeline always passes a context; outside one, pass your own.
	IAsyncEnumerable<TOutput> IProcessor<TInput, TOutput>.ProcessAsync(TInput input, CancellationToken cancellationToken)
		=> throw new InvalidOperationException($"{GetType().Name} needs a {nameof(ProcessContext)}; call ProcessAsync(input, context, cancellationToken).");
}
