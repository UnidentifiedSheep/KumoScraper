using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Spiders;
using Kumo.Pages.Html;
using Kumo.Testing;

namespace Kumo.Tests.Testing;

public sealed class TestSpidersTests
{
	private const string Catalog = """
		<a class="product" href="/p/1">1</a>
		<a class="product" href="/p/2">2</a>
		<a class="next" href="?page=2">next</a>
		""";

	[Fact]
	public async Task NavigateAsync_runs_private_handler()
	{
		using var page = Page.FromString<CatalogPage>(Catalog, "https://shop.test/catalog", "text/html");

		var requests = await new CatalogSpider().NavigateAsync(
			page,
			"ParseCatalog",
			TestContext.Current.CancellationToken);

		Assert.Equal(
			["https://shop.test/p/1", "https://shop.test/p/2", "https://shop.test/catalog?page=2"],
			requests.Select(r => r.Url.ToString()));
		Assert.Equal([typeof(ProductPage), typeof(ProductPage), typeof(CatalogPage)], requests.Select(r => r.PageType));
	}

	[Fact]
	public async Task NavigateAsync_unknown_handler_throws()
	{
		using var page = Page.FromString<CatalogPage>(Catalog, "https://shop.test/catalog", "text/html");

		await Assert.ThrowsAsync<InvalidOperationException>(
			() => new CatalogSpider().NavigateAsync(page, "Missing", TestContext.Current.CancellationToken));
	}

	private sealed class CatalogPage : HtmlPage;

	private sealed class ProductPage : HtmlPage;

	private sealed class CatalogSpider : Spider
	{
		public override IEnumerable<Request> Start() => [Get("https://shop.test/catalog", ParseCatalog)];

		private IEnumerable<Request> ParseCatalog(CatalogPage page)
		{
			foreach (var href in page.Document.Links(".product"))
				yield return Follow<ProductPage>(href);

			if (page.Document.Link(".next") is { } next)
				yield return Follow(next, ParseCatalog);
		}
	}
}
