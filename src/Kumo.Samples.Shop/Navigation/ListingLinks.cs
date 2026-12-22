using System.Runtime.CompilerServices;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Processing;
using Kumo.Samples.Shop.Pages;

namespace Kumo.Samples.Shop.Navigation;

public sealed class ListingLinks : IProcessor<ListingPage, Request>
{
	public async IAsyncEnumerable<Request> ProcessAsync(
		ListingPage input,
		[EnumeratorCancellation] CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(input);

		foreach (var href in input.ProductLinks)
			yield return Request.Get<ProductPage>(href);

		if (input.NextPage is { } next)
			yield return Request.Get<ListingPage>(next);

		await Task.CompletedTask;
	}
}
