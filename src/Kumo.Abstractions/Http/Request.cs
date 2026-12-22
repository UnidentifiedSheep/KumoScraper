using System.Text.Json;
using Kumo.Abstractions.Pages;

namespace Kumo.Abstractions.Http;

/// <summary>Serializable request: data only, so it can be stored in the queue and resumed.</summary>
public sealed record Request
{
	/// <summary>Absolute, or relative to the page the request was made from.</summary>
	public required Uri Url { get; init; }

	/// <summary>Decides the queue the request goes to and how the response is parsed.</summary>
	public required Type PageType { get; init; }

	public string Method { get; init; } = "GET";

	public IReadOnlyDictionary<string, string>? Headers { get; init; }

	public ReadOnlyMemory<byte> Body { get; init; }

	/// <summary>Higher is downloaded first.</summary>
	public int Priority { get; init; }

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

	/// <summary>Body serialized with <see cref="JsonSerializerOptions.Web"/>.</summary>
	public static Request PostJson<TPage>(string url, object body) where TPage : Page, new()
		=> Post<TPage>(url, JsonSerializer.SerializeToUtf8Bytes(body, JsonSerializerOptions.Web), "application/json");

	private static Uri ToUri(string url)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(url);
		return new Uri(url, UriKind.RelativeOrAbsolute);
	}
}
