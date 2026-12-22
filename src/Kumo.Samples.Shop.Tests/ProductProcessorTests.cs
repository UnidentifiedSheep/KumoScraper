using Kumo.Samples.Shop.Pages;

namespace Kumo.Samples.Shop.Tests;

public sealed class ProductProcessorTests
{
	[Fact]
	public async Task Builds_product_from_page()
	{
		using var listing = Fixture.Load<ListingPage>("listing-laptops-1.html", "/computers/laptops");
		using var page = Fixture.Load<ProductPage>("product-31.html", "/product/31", parent: listing);

		var products = await new ProductProcessor()
			.ProcessAsync(page, TestContext.Current.CancellationToken)
			.ToListAsync(TestContext.Current.CancellationToken);

		var product = Assert.Single(products);
		Assert.Equal("Packard 255 G2", product.Title);
		Assert.Equal(416.99m, product.Price);
		Assert.Equal(["128", "256", "512"], product.Options);
		Assert.Equal("Computers / Laptops", product.Category);
		Assert.Equal($"{Fixture.Base}/product/31", product.Url);
	}
}
