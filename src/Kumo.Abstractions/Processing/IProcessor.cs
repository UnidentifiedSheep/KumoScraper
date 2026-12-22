namespace Kumo.Abstractions.Processing;

public interface IProcessor<in TInput, out TOutput>
{
	IAsyncEnumerable<TOutput> ProcessAsync(TInput input, CancellationToken cancellationToken);
}
