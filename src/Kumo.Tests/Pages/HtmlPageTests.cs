using System.Text;
using Kumo.Abstractions.Pages;
using Kumo.Pages.Html;
using Kumo.Tests.Base;

namespace Kumo.Tests.Pages;

public sealed class HtmlPageTests
{
	private const string Html = """
		<html><body>
		  <h1>  Oil   filter
		        OC 90 </h1>
		  <span class="price">1 234,50 ₽</span>
		  <span class="bad-price">call us</span>
		  <a class="item" href="/p/1">one</a>
		  <a class="item" href="p/2">two</a>
		  <a class="item">no href</a>
		  <a class="next" href="https://other.test/page/2">next</a>
		</body></html>
		""";

	static HtmlPageTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

	[Fact]
	public void Text_is_trimmed_and_collapsed()
	{
		using var page = Load(Html);

		Assert.Equal("Oil filter OC 90", page.Document.Text("h1"));
	}

	[Fact]
	public void Missing_element_is_null_or_throws()
	{
		using var page = Load(Html);

		Assert.Null(page.Document.Text(".sku"));
		var e = Assert.Throws<MissingElementException>(() => page.Document.RequiredText(".sku"));
		Assert.Equal(".sku", e.Selector);
		Assert.Equal("https://shop.test/catalog/", e.Url);
	}

	[Fact]
	public void Links_are_absolute_and_skip_missing_href()
	{
		using var page = Load(Html);

		Assert.Equal(
			["https://shop.test/p/1", "https://shop.test/catalog/p/2"],
			page.Document.Links("a.item"));
		Assert.Equal("https://other.test/page/2", page.Document.RequiredLink("a.next"));
	}

	[Fact]
	public void Links_respect_relative_base_tag()
	{
		using var page = Load("<head><base href='/shop/'></head><a class='item' href='p/1'>1</a>");

		Assert.Equal(["https://shop.test/shop/p/1"], page.Document.Links("a.item"));
	}

	[Fact]
	public void Number_parses_price_or_returns_null()
	{
		using var page = Load(Html);

		Assert.Equal(1234.50m, page.Document.Number(".price"));
		Assert.Null(page.Document.Number(".bad-price"));
		Assert.Throws<MissingElementException>(() => page.Document.RequiredNumber(".bad-price"));
	}

	[Fact]
	public void Helpers_work_on_elements()
	{
		using var page = Load("<div class='card'><b class='sku'>A1</b></div><div class='card'><b class='sku'>B2</b></div>");

		Assert.Equal(["A1", "B2"], page.Document.QuerySelectorAll(".card").Select(c => c.RequiredText(".sku")));
	}

	[Fact]
	public void Charset_from_content_type()
	{
		var body = Encoding.GetEncoding(1251).GetBytes("<h1>Фильтр</h1>");
		using var page = Page.FromBytes<TestHtmlPage>(body, "https://shop.test/", "text/html; charset=windows-1251");

		Assert.Equal("Фильтр", page.Document.Text("h1"));
	}

	[Fact]
	public void Charset_from_meta_tag()
	{
		var body = Encoding.GetEncoding(1251).GetBytes("<meta charset='windows-1251'><h1>Фильтр</h1>");
		using var page = Page.FromBytes<TestHtmlPage>(body, "https://shop.test/", "text/html");

		Assert.Equal("Фильтр", page.Document.Text("h1"));
	}

	[Fact]
	public void Non_html_content_type_is_still_parsed_as_html()
	{
		using var page = Page.FromString<TestHtmlPage>("<h1>ok</h1>", "https://shop.test/", "text/plain");

		Assert.Equal("ok", page.Document.Text("h1"));
	}

	private static TestHtmlPage Load(string html)
		=> Page.FromString<TestHtmlPage>(html, "https://shop.test/catalog/", "text/html");

	private sealed class TestHtmlPage : HtmlPage;
}
