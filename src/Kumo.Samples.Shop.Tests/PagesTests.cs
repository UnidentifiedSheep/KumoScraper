using Kumo.Samples.Shop.Pages;

namespace Kumo.Samples.Shop.Tests;

public sealed class PagesTests
{
	[Fact]
	public void Home_lists_categories()
	{
		using var page = Fixture.Load<HomePage>("home.html", "");

		Assert.Equal([$"{Fixture.Base}/computers", $"{Fixture.Base}/phones"], page.CategoryLinks);
	}

	[Fact]
	public void Category_lists_subcategories()
	{
		using var page = Fixture.Load<CategoryPage>("category-computers.html", "/computers");

		Assert.Equal(
			[$"{Fixture.Base}/computers/laptops", $"{Fixture.Base}/computers/tablets"],
			page.SubcategoryLinks);
	}

	[Fact]
	public void Listing_first_page()
	{
		using var page = Fixture.Load<ListingPage>("listing-laptops-1.html", "/computers/laptops");

		Assert.Equal("Computers / Laptops", page.Category);
		Assert.Equal(Enumerable.Range(31, 6).Select(id => $"{Fixture.Base}/product/{id}"), page.ProductLinks);
		Assert.Equal($"{Fixture.Base}/computers/laptops?page=2", page.NextPage);
	}

	[Fact]
	public void Listing_last_page_has_no_next()
	{
		using var page = Fixture.Load<ListingPage>("listing-laptops-20.html", "/computers/laptops?page=20");

		Assert.Equal(3, page.ProductLinks.Count());
		Assert.Null(page.NextPage);
	}

	[Fact]
	public void Product_page()
	{
		using var listing = Fixture.Load<ListingPage>("listing-laptops-1.html", "/computers/laptops");
		using var page = Fixture.Load<ProductPage>("product-31.html", "/product/31", parent: listing);

		Assert.Equal("Packard 255 G2", page.Title);
		Assert.Equal(416.99m, page.Price);
		Assert.Equal("15.6\", AMD E2-3800 1.3GHz, 4GB, 500GB, Windows 8.1", page.Description);
		Assert.Equal(2, page.Reviews);
		Assert.Equal(2, page.Rating);
		Assert.Equal(["128", "256", "512"], page.Options);
		Assert.Equal("Computers / Laptops", page.Category);
	}

	[Fact]
	public void Product_without_parent_has_no_category()
	{
		using var page = Fixture.Load<ProductPage>("product-31.html", "/product/31");

		Assert.Null(page.Category);
	}
}
