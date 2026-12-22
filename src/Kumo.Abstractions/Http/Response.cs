using System.Collections.Frozen;

namespace Kumo.Abstractions.Http;

public sealed class Response
{
	public required Request Request { get; init; }

	/// <summary>Final URL after redirects.</summary>
	public required Uri Url { get; init; }

	public required int StatusCode { get; init; }

	/// <summary>Case-insensitive.</summary>
	public IReadOnlyDictionary<string, string> Headers
	{
		get;
		init => field = value.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
	} = FrozenDictionary<string, string>.Empty;

	public ReadOnlyMemory<byte> Body { get; init; }

	public DateTimeOffset FetchedAt { get; init; }

	public string? ContentType => Headers.GetValueOrDefault("Content-Type");

	public bool IsSuccess => StatusCode is >= 200 and < 300;
}
