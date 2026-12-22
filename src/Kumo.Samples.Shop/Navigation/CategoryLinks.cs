using System.Runtime.CompilerServices;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Processing;
using Kumo.Samples.Shop.Pages;

namespace Kumo.Samples.Shop.Navigation;

public sealed class CategoryLinks : IProcessor<CategoryPage, Request>
{
	public async IAsyncEnumerable<Request> ProcessAsync(
		CategoryPage input,
		[EnumeratorCancellation] CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(input);

		foreach (var href in input.SubcategoryLinks)
			yield return Request.Get<ListingPage>(href);

		await Task.CompletedTask;
	}
}
