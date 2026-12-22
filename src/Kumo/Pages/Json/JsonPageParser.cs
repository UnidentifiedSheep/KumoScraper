using System.Text.Json;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;

namespace Kumo.Pages.Json;

public sealed class JsonPageParser : IPageParser<JsonDocument>
{
	public static JsonPageParser Default { get; } = new();

	public JsonDocument Parse(Response response)
	{
		ArgumentNullException.ThrowIfNull(response);

		return JsonDocument.Parse(JsonBody.WithoutBom(response.Body));
	}
}
