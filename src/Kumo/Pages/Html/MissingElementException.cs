namespace Kumo.Pages.Html;

/// <summary>Usually means the layout changed.</summary>
public sealed class MissingElementException : Exception
{
	public MissingElementException(string selector, string? url, string? detail = null)
		: base($"'{selector}' {detail ?? "not found"} on {url ?? "page"}.")
	{
		Selector = selector;
		Url = url;
	}

	public string Selector { get; }

	public string? Url { get; }
}
