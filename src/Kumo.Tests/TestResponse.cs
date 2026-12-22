using System.Text;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;

namespace Kumo.Tests;

internal static class TestResponse
{
	public static Response Create(string url, string body, string? contentType = null)
		=> Create(url, Encoding.UTF8.GetBytes(body), contentType);

	public static Response Create(string url, byte[] body, string? contentType = null)
	{
		var uri = new Uri(url);
		var headers = contentType is null
			? new Dictionary<string, string>()
			: new Dictionary<string, string> { ["Content-Type"] = contentType };

		return new Response
		{
			Request = new Request { Url = uri, PageType = typeof(Page) },
			Url = uri,
			StatusCode = 200,
			Headers = headers,
			Body = body,
		};
	}
}
