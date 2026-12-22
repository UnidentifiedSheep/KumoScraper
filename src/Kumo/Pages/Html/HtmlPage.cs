using AngleSharp.Html.Dom;
using Kumo.Abstractions.Pages;

namespace Kumo.Pages.Html;

public abstract class HtmlPage : Page<IHtmlDocument>
{
	protected override IPageParser<IHtmlDocument> Parser => HtmlPageParser.Default;
}
