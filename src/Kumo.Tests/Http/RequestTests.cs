using System.Text;
using Kumo.Abstractions.Http;
using Kumo.Pages.Html;

namespace Kumo.Tests.Http;

public sealed class RequestTests
{
	[Fact]
	public void Get_keeps_page_type_and_relative_url()
	{
		var request = Request.Get<ProductPage>("/p/1");

		Assert.Equal(typeof(ProductPage), request.PageType);
		Assert.Equal("GET", request.Method);
		Assert.False(request.Url.IsAbsoluteUri);
	}

	[Fact]
	public void PostJson_serializes_body_with_web_defaults()
	{
		var request = Request.PostJson<ProductPage>("https://api.test/search", new { Query = "filter", Cursor = "abc" });

		Assert.Equal("POST", request.Method);
		Assert.Equal("application/json", request.Headers?["Content-Type"]);
		Assert.Equal("""{"query":"filter","cursor":"abc"}""", Encoding.UTF8.GetString(request.Body.Span));
	}

	[Fact]
	public void Get_rejects_empty_url() => Assert.Throws<ArgumentException>(() => Request.Get<ProductPage>(" "));

	private sealed class ProductPage : HtmlPage;
}
