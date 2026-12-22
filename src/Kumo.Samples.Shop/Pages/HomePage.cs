using Kumo.Pages.Html;

namespace Kumo.Samples.Shop.Pages;

public sealed class HomePage : HtmlPage
{
	public IEnumerable<string> CategoryLinks => Document.Links("a.category-link");
}
