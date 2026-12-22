namespace Kumo.Fetching;

/// <summary>A journaled page; its body lives in the raw store.</summary>
public sealed record PageRecord(
	string Url,
	int StatusCode,
	IReadOnlyDictionary<string, string> Headers,
	DateTimeOffset FetchedAt,
	string RawKey,
	byte[] Request);
