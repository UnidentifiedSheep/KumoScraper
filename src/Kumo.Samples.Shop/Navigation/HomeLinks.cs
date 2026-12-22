using System.Runtime.CompilerServices;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Processing;
using Kumo.Samples.Shop.Pages;

namespace Kumo.Samples.Shop.Navigation;

public sealed class HomeLinks : IProcessor<HomePage, Request>
{
	public async IAsyncEnumerable<Request> ProcessAsync(
		HomePage input,
		[EnumeratorCancellation] CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(input);

		foreach (var href in input.CategoryLinks)
			yield return Request.Get<CategoryPage>(href);

		await Task.CompletedTask;
	}
}
