using AngleSharp.Dom;
using Kumo.Pages.Html;

namespace Kumo.Samples.Shop.Pages;

public sealed class ProductPage : HtmlPage
{
	public string Title => Caption.RequiredText(".title");

	public decimal Price => Caption.RequiredNumber(".price");

	public string Description => Caption.RequiredText(".description");

	public int Reviews => (int)Document.RequiredNumber(".ratings [itemprop=reviewCount]");

	public int Rating => Document.QuerySelectorAll(".ratings .ws-icon-star").Length;

	/// <summary>Available variants, e.g. HDD sizes; disabled ones are skipped.</summary>
	public IReadOnlyList<string> Options
		=> [.. Document.QuerySelectorAll(".swatches button.swatch:not([disabled])").Select(b => b.GetAttribute("value") ?? "")];

	/// <summary>Not shown on the product page; taken from the listing it was found on.</summary>
	public string? Category => ParentAs<ListingPage>()?.Category;

	private IElement Caption => Document.QuerySelector(".caption")
		?? throw new MissingElementException(".caption", Url.ToString());
}
