using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using AngleSharp;
using AngleSharp.Html.Dom;
using AngleSharp.Io;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;

namespace Kumo.Pages.Html;

/// <summary>
/// Charset comes from <c>Content-Type</c>, then BOM or <c>&lt;meta charset&gt;</c>.
/// Relative links resolve against the response URL.
/// </summary>
public sealed class HtmlPageParser : IPageParser<IHtmlDocument>
{
	private readonly Encoding? _encoding;

	static HtmlPageParser() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

	/// <param name="encoding">Forces the encoding regardless of headers and meta tags.</param>
	public HtmlPageParser(Encoding? encoding = null) => _encoding = encoding;

	public static HtmlPageParser Default { get; } = new();

	public IHtmlDocument Parse(Response response)
	{
		ArgumentNullException.ThrowIfNull(response);

		var context = BrowsingContext.New(Configuration.Default);
		var contentType = ContentType(response);

		var document = context
			.OpenAsync(r => r
				.Content(ToStream(response.Body))
				.Address(response.Url)
				.Header(HeaderNames.ContentType, contentType))
			.GetAwaiter()
			.GetResult();

		return (IHtmlDocument)document;
	}

	// Always parse as HTML, keeping only the charset of the original content type.
	private string ContentType(Response response)
	{
		var charset = _encoding?.WebName;
		if (charset is null && MediaTypeHeaderValue.TryParse(response.ContentType, out var header))
			charset = header.CharSet?.Trim('"');

		return string.IsNullOrEmpty(charset) ? "text/html" : $"text/html; charset={charset}";
	}

	private static MemoryStream ToStream(ReadOnlyMemory<byte> body)
		=> MemoryMarshal.TryGetArray(body, out var segment)
			? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
			: new MemoryStream(body.ToArray(), writable: false);
}
