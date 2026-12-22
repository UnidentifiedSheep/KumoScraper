using Kumo.Abstractions.Pages;
using Kumo.Pages.Html;
using Kumo.Pages.Json;
using Kumo.Testing;

namespace Kumo.Tests.Testing;

public sealed class TestPagesTests
{
	[Fact]
	public void FromFile_keeps_bytes_and_detects_html()
	{
		using var page = Page.FromFile<CatalogPage>("Fixtures/cp1251.html", "https://shop.test/catalog");

		Assert.Equal("text/html", page.Response.ContentType);
		Assert.Equal("Фильтр масляный", page.Document.Text("h1"));
		Assert.Equal("https://shop.test/catalog?page=2", page.Document.Link(".next"));
	}

	[Fact]
	public void FromFile_detects_json()
	{
		using var page = Page.FromFile<ProductApiPage>("Fixtures/product.json", "https://api.test/p");

		Assert.Equal("application/json", page.Response.ContentType);
		Assert.Equal(new ProductDto("OC90", 12.5m), page.Document);
	}

	[Fact]
	public void Page_is_a_leaf_with_parent()
	{
		using var parent = Page.FromString<CatalogPage>("<h1>Bosch</h1>", "https://shop.test/bosch");
		using var page = Page.FromString<ItemPage>("<b>OC90</b>", "https://shop.test/p/1", parent: parent);

		Assert.Equal(typeof(ItemPage), page.Response.Request.PageType);
		Assert.Null(page.Response.Request.Handler);
		Assert.Equal("Bosch", page.ParentAs<CatalogPage>()?.Document.Text("h1"));
	}

	private sealed class CatalogPage : HtmlPage;

	private sealed class ItemPage : HtmlPage;

	private sealed record ProductDto(string Sku, decimal Price);

	private sealed class ProductApiPage : JsonPage<ProductDto>;
}
