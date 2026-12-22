using System.Runtime.CompilerServices;
using Kumo.Abstractions.Processing;
using Kumo.Samples.Shop.Pages;

namespace Kumo.Samples.Shop;

public sealed class ProductProcessor : IProcessor<ProductPage, Product>
{
	public async IAsyncEnumerable<Product> ProcessAsync(
		ProductPage input,
		[EnumeratorCancellation] CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(input);

		yield return new Product(
			input.Title,
			input.Price,
			input.Description,
			input.Reviews,
			input.Rating,
			input.Options,
			input.Category,
			input.Url.ToString());

		await Task.CompletedTask;
	}
}
