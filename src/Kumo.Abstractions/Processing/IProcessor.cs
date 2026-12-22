namespace Kumo.Abstractions.Processing;

/// <summary>Extracts data from a page or from an item of a previous stage.</summary>
public interface IProcessor<in TInput, out TOutput>
{
	IAsyncEnumerable<TOutput> ProcessAsync(TInput input, CancellationToken cancellationToken);
}
