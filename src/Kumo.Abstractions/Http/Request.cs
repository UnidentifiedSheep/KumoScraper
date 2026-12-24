using System.Text.Json;
using Kumo.Abstractions.Pages;

namespace Kumo.Abstractions.Http;

public sealed record Request
{
	/// <summary>Absolute, or relative to the page the request was made from.</summary>
	public required Uri Url { get; init; }

	public required Type PageType { get; init; }

	public string Method { get; init; } = "GET";

	public IReadOnlyDictionary<string, string>? Headers { get; init; }

	public ReadOnlyMemory<byte> Body { get; init; }

	/// <summary>Higher is downloaded first.</summary>
	public int Priority { get; init; }

	/// <summary>Your own data carried to the page (<c>page.Meta</c>); not part of the fingerprint, so the first of two equal requests wins.</summary>
	public IReadOnlyDictionary<string, string>? Meta { get; init; }

	public static Request Get<TPage>(string url) where TPage : Page, new() => Get<TPage>(ToUri(url));

	public static Request Get<TPage>(Uri url) where TPage : Page, new()
		=> new() { Url = url, PageType = typeof(TPage) };

	public static Request Post<TPage>(string url, ReadOnlyMemory<byte> body, string contentType)
		where TPage : Page, new()
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(contentType);

		return new Request
		{
			Url = ToUri(url),
			PageType = typeof(TPage),
			Method = "POST",
			Body = body,
			Headers = new Dictionary<string, string> { ["Content-Type"] = contentType },
		};
	}

	public static Request PostJson<TPage>(string url, object body) where TPage : Page, new()
		=> Post<TPage>(url, JsonSerializer.SerializeToUtf8Bytes(body, JsonSerializerOptions.Web), "application/json");

	/// <summary>A copy with <paramref name="key"/> set in <see cref="Meta"/>.</summary>
	public Request With(string key, string value)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(key);
		ArgumentNullException.ThrowIfNull(value);

		var meta = new Dictionary<string, string>(Meta ?? new Dictionary<string, string>(), StringComparer.Ordinal) { [key] = value };
		return this with { Meta = meta };
	}

	/// <summary>A copy with header <paramref name="name"/> set; the request's own headers win over the site's.</summary>
	public Request WithHeader(string name, string value)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentNullException.ThrowIfNull(value);

		var headers = new Dictionary<string, string>(Headers ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase) { [name] = value };
		return this with { Headers = headers };
	}

	private static Uri ToUri(string url)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(url);
		return new Uri(url, UriKind.RelativeOrAbsolute);
	}
}
