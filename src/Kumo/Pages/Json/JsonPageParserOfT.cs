using System.Text.Json;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;

namespace Kumo.Pages.Json;

public sealed class JsonPageParser<T>(JsonSerializerOptions? options = null) : IPageParser<T>
{
	private readonly JsonSerializerOptions _options = options ?? JsonSerializerOptions.Web;

	public T Parse(Response response)
	{
		ArgumentNullException.ThrowIfNull(response);

		return JsonSerializer.Deserialize<T>(JsonBody.WithoutBom(response.Body).Span, _options)
			?? throw new JsonException($"'{response.Url}' returned null instead of {typeof(T).Name}.");
	}
}
