using System.Text;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Spiders;
using Kumo.Spiders;

namespace Kumo.Tests.Spiders;

public sealed class SpiderTests
{
	[Fact]
	public void Start_captures_handler_name_and_page_type()
	{
		var request = new ShopSpider().Start().Single();

		Assert.Equal(nameof(ShopSpider.ParseCatalog), request.Handler);
		Assert.Equal(typeof(CatalogPage), request.PageType);
	}

	[Fact]
	public void Follow_rejects_lambda()
		=> Assert.Throws<ArgumentException>(() => new ShopSpider().FollowLambda());

	[Fact]
	public void Describe_finds_handlers_and_ignores_helpers()
	{
		var descriptor = SpiderDescriptor.Describe(typeof(ShopSpider));

		Assert.Equal(
			[nameof(ShopSpider.ParseCatalog), nameof(ShopSpider.ParseItem)],
			descriptor.Handlers.Keys.Order());
		Assert.False(descriptor.Handlers[nameof(ShopSpider.ParseItem)].IsAsync);
	}

	[Fact]
	public void Describe_reports_all_invalid_handlers()
	{
		var e = Assert.Throws<InvalidOperationException>(() => SpiderDescriptor.Describe(typeof(BrokenSpider)));

		Assert.Contains("'Parse' is overloaded", e.Message, StringComparison.Ordinal);
		Assert.Contains("'ParseAbstract'", e.Message, StringComparison.Ordinal);
	}

	[Fact]
	public async Task Dispatch_runs_handler_named_in_request()
	{
		var spider = new ShopSpider();
		var dispatcher = new SpiderDispatcher(spider, SpiderDescriptor.Describe(typeof(ShopSpider)));
		using var page = Page.Create<CatalogPage>(Respond(spider.Start().Single(), "a,b"));

		var requests = await dispatcher.Dispatch(page).ToListAsync(TestContext.Current.CancellationToken);

		Assert.Equal(["/item/a", "/item/b", "?page=2"], requests.Select(r => r.Url.ToString()));
		Assert.Equal([null, null, nameof(ShopSpider.ParseCatalog)], requests.Select(r => r.Handler));
	}

	[Fact]
	public void Dispatch_leaf_page_throws()
	{
		var dispatcher = new SpiderDispatcher(new ShopSpider(), SpiderDescriptor.Describe(typeof(ShopSpider)));
		var leaf = new Request { Url = new Uri("/item/a", UriKind.Relative), PageType = typeof(ItemPage) };
		using var page = Page.Create<ItemPage>(Respond(leaf, ""));

		Assert.Throws<InvalidOperationException>(() => dispatcher.Dispatch(page));
	}

	[Fact]
	public void Document_is_parsed_lazily_once()
	{
		using var page = Page.Create<CatalogPage>(Respond(new ShopSpider().Start().Single(), "a,b"));

		Assert.False(page.IsParsed);
		Assert.Same(page.Document, page.Document);
		Assert.True(page.IsParsed);
	}

	private static Response Respond(Request request, string body) => new()
	{
		Request = request,
		Url = new Uri("https://shop.test/catalog"),
		StatusCode = 200,
		Body = Encoding.UTF8.GetBytes(body),
	};
}

file sealed class CsvParser : IPageParser<string[]>
{
	public string[] Parse(Response response)
		=> Encoding.UTF8.GetString(response.Body.Span).Split(',', StringSplitOptions.RemoveEmptyEntries);
}

file abstract class CsvPage : Page<string[]>
{
	protected override IPageParser<string[]> Parser { get; } = new CsvParser();
}

file sealed class CatalogPage : CsvPage;

file sealed class ItemPage : CsvPage;

file sealed class ShopSpider : Spider
{
	public override IEnumerable<Request> Start() => [Get("https://shop.test/catalog", ParseCatalog)];

	public async IAsyncEnumerable<Request> ParseCatalog(CatalogPage page)
	{
		foreach (var id in page.Document)
			yield return Follow<ItemPage>($"/item/{id}");

		yield return Follow("?page=2", ParseCatalog);
		await Task.CompletedTask;
	}

	public static IEnumerable<Request> ParseItem(ItemPage page) => [];

	public static bool HasNext(CatalogPage page) => page.Document.Length > 0;

	public void FollowLambda() => Follow("/x", (CatalogPage _) => Enumerable.Empty<Request>());
}

file sealed class BrokenSpider : Spider
{
	public override IEnumerable<Request> Start() => [];

	public static IEnumerable<Request> Parse(CatalogPage page) => [];

	public static IEnumerable<Request> Parse(ItemPage page) => [];

	public static IEnumerable<Request> ParseAbstract(CsvPage page) => [];
}
