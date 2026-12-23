using System.Text.Json;
using Kumo.Abstractions.Http;

namespace Kumo.Abstractions.Serialization;

public sealed class RequestSerializer(TypeRegistry types)
{
	public byte[] Serialize(Request request)
	{
		ArgumentNullException.ThrowIfNull(request);

		var dto = new RequestDto(
			request.Url.OriginalString,
			types.NameOf(request.PageType),
			request.Method,
			request.Headers,
			request.Body.IsEmpty ? null : request.Body.ToArray(),
			request.Priority,
			request.Meta);

		return JsonSerializer.SerializeToUtf8Bytes(dto, JsonSerializerOptions.Web);
	}

	public Request Deserialize(ReadOnlySpan<byte> json)
	{
		var dto = JsonSerializer.Deserialize<RequestDto>(json, JsonSerializerOptions.Web)
			?? throw new JsonException("Request is null.");

		return new Request
		{
			Url = new Uri(dto.Url, UriKind.RelativeOrAbsolute),
			PageType = types.Resolve(dto.PageType),
			Method = dto.Method,
			Headers = dto.Headers,
			Body = dto.Body,
			Priority = dto.Priority,
			Meta = dto.Meta,
		};
	}

	private sealed record RequestDto(
		string Url,
		string PageType,
		string Method,
		IReadOnlyDictionary<string, string>? Headers,
		byte[]? Body,
		int Priority,
		IReadOnlyDictionary<string, string>? Meta = null);
}
