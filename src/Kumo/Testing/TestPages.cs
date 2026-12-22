using System.Text;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;

namespace Kumo.Testing;

/// <summary>Pages built without network, for tests of processors and spiders.</summary>
public static class TestPages
{
	extension(Page)
	{
		/// <summary>Bytes are not re-encoded; content type defaults from the file extension.</summary>
		public static TPage FromFile<TPage>(string path, string url, string? contentType = null, Page? parent = null)
			where TPage : Page, new()
			=> FromBytes<TPage>(File.ReadAllBytes(path), url, contentType ?? ContentTypeOf(path), parent);

		public static TPage FromString<TPage>(string content, string url, string? contentType = null, Page? parent = null)
			where TPage : Page, new()
			=> FromBytes<TPage>(Encoding.UTF8.GetBytes(content), url, contentType, parent);

		public static TPage FromBytes<TPage>(byte[] body, string url, string? contentType = null, Page? parent = null)
			where TPage : Page, new()
		{
			ArgumentNullException.ThrowIfNull(body);
			ArgumentException.ThrowIfNullOrWhiteSpace(url);

			var uri = new Uri(url, UriKind.Absolute);
			var response = new Response
			{
				Request = new Request { Url = uri, PageType = typeof(TPage) },
				Url = uri,
				StatusCode = 200,
				Headers = contentType is null
					? new Dictionary<string, string>()
					: new Dictionary<string, string> { ["Content-Type"] = contentType },
				Body = body,
				FetchedAt = DateTimeOffset.UtcNow,
			};

			return Page.Create<TPage>(response, parent);
		}
	}

	private static string? ContentTypeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
	{
		".html" or ".htm" => "text/html",
		".json" => "application/json",
		".xml" => "application/xml",
		_ => null,
	};
}
