using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Tests.Base;

namespace Kumo.Tests.Pages;

public sealed class PageTests
{
	[Fact]
	public void Document_is_parsed_lazily_once()
	{
		using var page = Page.FromString<CsvPage>("a,b", "https://shop.test/list.csv");

		Assert.False(page.IsParsed);
		Assert.Same(page.Document, page.Document);
		Assert.True(page.IsParsed);
	}

	[Fact]
	public void Disposed_page_has_no_document()
	{
		var page = Page.FromString<CsvPage>("a,b", "https://shop.test/list.csv");
		page.Dispose();

		Assert.Throws<ObjectDisposedException>(() => page.Document);
	}

	[Fact]
	public void Owned_parent_goes_away_with_the_page_and_a_given_one_does_not()
	{
		var owned = Page.FromString<CsvPage>("a", "https://shop.test/1.csv");
		var given = Page.FromString<CsvPage>("b", "https://shop.test/2.csv");
		var ownerOfParent = Page.Create<CsvPage>(given.Response, owned, ownsParent: true);
		var borrower = Page.FromString<CsvPage>("c", "https://shop.test/3.csv", parent: given);

		ownerOfParent.Dispose();
		borrower.Dispose();

		Assert.Throws<ObjectDisposedException>(() => owned.Document);
		Assert.Equal(["b"], given.Document);
		given.Dispose();
	}

	[Fact]
	public void Create_rejects_abstract_page_type()
		=> Assert.Throws<ArgumentException>(
			() => Page.Create(typeof(Page), Page.FromString<CsvPage>("", "https://shop.test/").Response));

	private sealed class CsvParser : IPageParser<string[]>
	{
		public string[] Parse(Response response)
			=> System.Text.Encoding.UTF8.GetString(response.Body.Span).Split(',');
	}

	private sealed class CsvPage : Page<string[]>
	{
		protected override IPageParser<string[]> Parser { get; } = new CsvParser();
	}
}
