namespace Kumo.Fetching;

/// <summary>A downloaded page in a journal: the response without its body, which lives in the raw store.</summary>
/// <param name="Request">Serialized with <c>RequestSerializer</c>.</param>
public sealed record PageRecord(
	string Url,
	int StatusCode,
	IReadOnlyDictionary<string, string> Headers,
	DateTimeOffset FetchedAt,
	string RawKey,
	byte[] Request);
