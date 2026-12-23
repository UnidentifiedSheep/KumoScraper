using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;

namespace Kumo.Fetching;

public sealed class PageLoader(IKumoStore store, IRawStore raw, TypeRegistry types)
{
	private readonly RequestSerializer _requests = new(types);

	/// <param name="parentDepth">0 — no parent, 1 — the parent only, and so on.</param>
	public async Task<Page> LoadAsync(Guid runId, JournalEntry entry, int parentDepth, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(entry);
		ArgumentOutOfRangeException.ThrowIfNegative(parentDepth);

		var record = PageJournal.Read(entry);
		var body = record.RawKey is { } key
			? await raw.GetAsync(key, cancellationToken).ConfigureAwait(false)
			: throw new BodyNotStoredException(entry.Type, entry.Seq);

		var parent = parentDepth > 0 && entry.Parent is { } reference
			? await LoadAsync(runId, reference, parentDepth - 1, cancellationToken).ConfigureAwait(false)
			: null;

		var response = new Response
		{
			Request = _requests.Deserialize(record.Request),
			Url = new Uri(record.Url),
			StatusCode = record.StatusCode,
			Headers = record.Headers,
			Body = body,
			FetchedAt = record.FetchedAt,
		};

		return Page.Create(types.Resolve(entry.Type), response, parent, ownsParent: true);
	}

	/// <summary><c>null</c> when the entry is gone (the run was deleted).</summary>
	public async Task<Page?> LoadAsync(Guid runId, EntryRef reference, int parentDepth, CancellationToken cancellationToken)
	{
		var entries = await store.ReadAsync(runId, reference.Stage, reference.Seq - 1, 1, Partition.All, cancellationToken)
			.ConfigureAwait(false);

		return entries.FirstOrDefault(e => e.Seq == reference.Seq) is { } entry
			? await LoadAsync(runId, entry, parentDepth, cancellationToken).ConfigureAwait(false)
			: null;
	}
}
