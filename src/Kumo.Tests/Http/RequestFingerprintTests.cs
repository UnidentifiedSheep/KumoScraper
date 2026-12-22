using System.Text;
using Kumo.Abstractions.Http;
using Kumo.Pages.Html;

namespace Kumo.Tests.Http;

public sealed class RequestFingerprintTests
{
	[Theory]
	[InlineData("https://Shop.TEST/a?b=2&a=1#top", "https://shop.test/a?a=1&b=2")]
	[InlineData("https://shop.test:443/a", "https://shop.test/a")]
	[InlineData("http://shop.test:8080/A/b", "http://shop.test:8080/A/b")]
	[InlineData("https://shop.test", "https://shop.test/")]
	public void Normalizes_url(string url, string expected)
		=> Assert.Equal(expected, RequestFingerprint.NormalizeUrl(new Uri(url)));

	[Fact]
	public void Same_request_in_another_form_has_the_same_fingerprint()
		=> Assert.Equal(
			RequestFingerprint.Compute(Request.Get<PageA>("https://shop.test/a?x=1&y=2")),
			RequestFingerprint.Compute(Request.Get<PageA>("https://SHOP.test/a?y=2&x=1#frag")));

	[Fact]
	public void Method_body_and_page_type_change_the_fingerprint()
	{
		var fingerprints = new[]
		{
			RequestFingerprint.Compute(Request.Get<PageA>("https://shop.test/a")),
			RequestFingerprint.Compute(Request.Get<PageB>("https://shop.test/a")),
			RequestFingerprint.Compute(Request.Post<PageA>("https://shop.test/a", Encoding.UTF8.GetBytes("1"), "text/plain")),
			RequestFingerprint.Compute(Request.Post<PageA>("https://shop.test/a", Encoding.UTF8.GetBytes("2"), "text/plain")),
		};

		Assert.Equal(fingerprints.Length, fingerprints.Distinct().Count());
	}

	[Fact]
	public void Relative_url_throws()
		=> Assert.Throws<ArgumentException>(() => RequestFingerprint.Compute(Request.Get<PageA>("/a")));

	private sealed class PageA : HtmlPage;

	private sealed class PageB : HtmlPage;
}
