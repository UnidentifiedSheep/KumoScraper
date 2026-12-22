using Kumo.Pages.Html;

namespace Kumo.Samples.Shop.Pages;

public sealed class CategoryPage : HtmlPage
{
	public IEnumerable<string> SubcategoryLinks => Document.Links("a.subcategory-link");
}
