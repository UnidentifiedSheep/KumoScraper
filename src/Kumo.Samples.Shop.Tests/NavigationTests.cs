using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Processing;
using Kumo.Samples.Shop.Navigation;
using Kumo.Samples.Shop.Pages;

namespace Kumo.Samples.Shop.Tests;

public sealed class NavigationTests
{
	[Fact]
	public async Task Home_leads_to_categories()
	{
		using var page = Fixture.Load<HomePage>("home.html", "");

		var requests = await Run(new HomeLinks(), page);

		Assert.All(requests, r => Assert.Equal(typeof(CategoryPage), r.PageType));
		Assert.Equal([$"{Fixture.Base}/computers", $"{Fixture.Base}/phones"], requests.Select(r => r.Url.ToString()));
	}

	[Fact]
	public async Task Category_leads_to_listings()
	{
		using var page = Fixture.Load<CategoryPage>("category-computers.html", "/computers");

		var requests = await Run(new CategoryLinks(), page);

		Assert.All(requests, r => Assert.Equal(typeof(ListingPage), r.PageType));
		Assert.Equal(2, requests.Count);
	}

	[Fact]
	public async Task Listing_leads_to_products_and_next_page()
	{
		using var page = Fixture.Load<ListingPage>("listing-laptops-1.html", "/computers/laptops");

		var requests = await Run(new ListingLinks(), page);

		Assert.Equal(6, requests.Count(r => r.PageType == typeof(ProductPage)));
		var next = Assert.Single(requests, r => r.PageType == typeof(ListingPage));
		Assert.Equal($"{Fixture.Base}/computers/laptops?page=2", next.Url.ToString());
	}

	[Fact]
	public async Task Last_listing_page_stops()
	{
		using var page = Fixture.Load<ListingPage>("listing-laptops-20.html", "/computers/laptops?page=20");

		var requests = await Run(new ListingLinks(), page);

		Assert.All(requests, r => Assert.Equal(typeof(ProductPage), r.PageType));
	}

	private static async Task<List<Request>> Run<TPage>(IProcessor<TPage, Request> navigator, TPage page)
		where TPage : Page
		=> await navigator
			.ProcessAsync(page, TestContext.Current.CancellationToken)
			.ToListAsync(TestContext.Current.CancellationToken);
}
