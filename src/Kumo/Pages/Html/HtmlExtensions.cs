using AngleSharp.Dom;

namespace Kumo.Pages.Html;

/// <summary>Nullable helpers return <c>null</c> when nothing matches; <c>Required*</c> throw.</summary>
public static class HtmlExtensions
{
	public static bool Exists(this IParentNode node, string selector) => node.QuerySelector(selector) is not null;

	/// <summary>Trimmed text with collapsed whitespace.</summary>
	public static string? Text(this IParentNode node, string selector)
		=> node.QuerySelector(selector) is { } element ? Normalize(element.TextContent) : null;

	public static string RequiredText(this IParentNode node, string selector)
		=> node.Text(selector) ?? throw Missing(node, selector);

	public static string? Attr(this IParentNode node, string selector, string name)
		=> node.QuerySelector(selector)?.GetAttribute(name);

	public static string RequiredAttr(this IParentNode node, string selector, string name)
		=> node.Attr(selector, name) ?? throw Missing(node, selector, $"has no '{name}' attribute or was not found");

	/// <summary>Absolute <c>href</c>s of all matches, in document order.</summary>
	public static IEnumerable<string> Links(this IParentNode node, string selector)
		=> node.QuerySelectorAll(selector).Select(Href).OfType<string>();

	public static string? Link(this IParentNode node, string selector)
		=> node.QuerySelector(selector) is { } element ? Href(element) : null;

	public static string RequiredLink(this IParentNode node, string selector)
		=> node.Link(selector) ?? throw Missing(node, selector, "has no link or was not found");

	/// <summary>Number from text like <c>"1 234,56 ₽"</c> or <c>"$1,234.56"</c>.</summary>
	public static decimal? Number(this IParentNode node, string selector)
		=> node.Text(selector) is { } text && Numbers.TryParse(text, out var value) ? value : null;

	public static decimal RequiredNumber(this IParentNode node, string selector)
		=> node.Number(selector) ?? throw Missing(node, selector, "is not a number or was not found");

	private static string? Href(IElement element)
		=> element.GetAttribute("href") is { } href ? element.HyperReference(href).Href : null;

	private static string Normalize(string text)
		=> string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

	private static MissingElementException Missing(IParentNode node, string selector, string? detail = null)
	{
		var document = node as IDocument ?? (node as INode)?.Owner;
		return new MissingElementException(selector, document?.Url, detail);
	}
}
