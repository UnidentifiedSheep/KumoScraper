using Kumo.Abstractions.Processing;

namespace Kumo.Pipelines;

/// <summary>A processor made of a lambda from <c>Select</c>, <c>SelectMany</c> or <c>Where</c>.</summary>
internal sealed class DelegateProcessor<TInput, TOutput>(Func<TInput, CancellationToken, IAsyncEnumerable<TOutput>> body)
	: IProcessor<TInput, TOutput>
{
	public IAsyncEnumerable<TOutput> ProcessAsync(TInput input, CancellationToken cancellationToken) => body(input, cancellationToken);
}

internal static class DelegateProcessors
{
	public static DelegateProcessor<TInput, TOutput> Select<TInput, TOutput>(Func<TInput, TOutput> selector)
		=> new((input, _) => One(selector(input)));

	public static DelegateProcessor<TInput, TOutput> Select<TInput, TOutput>(Func<TInput, CancellationToken, Task<TOutput>> selector)
		=> new((input, token) => OneAsync(selector(input, token)));

	public static DelegateProcessor<TInput, TOutput> SelectMany<TInput, TOutput>(Func<TInput, IEnumerable<TOutput>> selector)
		=> new((input, _) => selector(input).ToAsyncEnumerable());

	public static DelegateProcessor<T, T> Where<T>(Func<T, bool> predicate)
		=> new((input, _) => predicate(input) ? One(input) : AsyncEnumerable.Empty<T>());

	private static IAsyncEnumerable<T> One<T>(T item) => new[] { item }.ToAsyncEnumerable();

	private static async IAsyncEnumerable<T> OneAsync<T>(Task<T> item)
	{
		yield return await item.ConfigureAwait(false);
	}
}
