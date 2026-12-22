using Kumo.Pages.Html;

namespace Kumo.Samples.Shop.Pages;

public sealed class ListingPage : HtmlPage
{
	/// <summary>"Computers / Laptops".</summary>
	public string Category => Document.RequiredText("h1.page-header");

	public IEnumerable<string> ProductLinks => Document.Links(".thumbnail a.title");

	public string? NextPage => Document.Link("a.page-link[rel=next]");
}
