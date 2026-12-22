using System.Text.Json;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;

namespace Kumo.Fetching;

/// <summary>Pages of a site are journaled per page type, so a processor reads only its own pages.</summary>
public static class PageJournal
{
	public static string StageOf(TypeRegistry types, string site, Type pageType)
	{
		ArgumentNullException.ThrowIfNull(types);
		ArgumentException.ThrowIfNullOrWhiteSpace(site);

		return $"{site}:{types.NameOf(pageType)}";
	}

	/// <summary>Entry type is the page type, payload a <see cref="PageRecord"/>.</summary>
	public static NewJournalEntry Entry(
		TypeRegistry types,
		RequestSerializer requests,
		Response response,
		string rawKey,
		EntryRef? parent)
	{
		ArgumentNullException.ThrowIfNull(types);
		ArgumentNullException.ThrowIfNull(requests);
		ArgumentNullException.ThrowIfNull(response);

		var record = new PageRecord(
			response.Url.ToString(),
			response.StatusCode,
			response.Headers,
			response.FetchedAt,
			rawKey,
			requests.Serialize(response.Request));

		return new NewJournalEntry(
			types.NameOf(response.Request.PageType),
			JsonSerializer.SerializeToUtf8Bytes(record, JsonSerializerOptions.Web),
			parent);
	}

	public static PageRecord Read(JournalEntry entry)
	{
		ArgumentNullException.ThrowIfNull(entry);

		return JsonSerializer.Deserialize<PageRecord>(entry.Payload.Span, JsonSerializerOptions.Web)
			?? throw new JsonException($"Page entry {entry.Seq} is empty.");
	}
}
