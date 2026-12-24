namespace Kumo.Fetching;

/// <summary>A journaled page; its body lives in the raw store.</summary>
/// <param name="RawKey">Null: the page went straight to a direct sink and its body was not stored.</param>
/// <param name="Proxy">Scheme, host and port of the proxy it came through; null when direct.</param>
/// <param name="Depth">Of the request that brought it; its children are queued one deeper.</param>
/// <param name="Reason">Why the site turned it away; only for kept rejected answers.</param>
public sealed record PageRecord(
	string Url,
	int StatusCode,
	IReadOnlyDictionary<string, string> Headers,
	DateTimeOffset FetchedAt,
	string? RawKey,
	byte[] Request,
	string? Proxy = null,
	int? Depth = null,
	string? Reason = null);
