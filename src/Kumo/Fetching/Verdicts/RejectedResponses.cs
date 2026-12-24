using System.Collections.Concurrent;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;

namespace Kumo.Fetching.Verdicts;

/// <summary>Answers a site turned away, kept when the site asks for them (<see cref="SiteOptions.KeepRejected"/>).</summary>
internal sealed class RejectedResponses(IKumoStore store, IRawStore raw, TypeRegistry types)
{
	private const string Suffix = "#rejected";

	private readonly RequestSerializer _requests = new(types);
	private readonly ConcurrentDictionary<(Guid RunId, string Stage), Kept> _kept = new();

	public static string StageOf(TypeRegistry types, string site, Type pageType) => PageJournal.StageOf(types, site, pageType) + Suffix;

	/// <summary>The entry to append together with the request's end; null when the site keeps no such answer or has kept enough.</summary>
	public async Task<(string Stage, NewJournalEntry Entry)?> PrepareAsync(Attempt attempt, string reason, CancellationToken cancellationToken)
	{
		if (attempt.Site?.KeptRejected is not { } keep || attempt.Response is not { } response || !keep.Which(response))
			return null;

		var stage = StageOf(types, attempt.Request.Site, attempt.Request.Request.PageType);
		if (!await TakeAsync(attempt.RunId, stage, keep.Max, cancellationToken).ConfigureAwait(false))
			return null;

		var rawKey = await raw.PutAsync(attempt.RunId, response.Body, cancellationToken).ConfigureAwait(false);
		return (stage, PageJournal.Entry(types, _requests, response, rawKey, attempt.Request.Parent, attempt.Proxy, attempt.Request.Depth, reason));
	}

	// A place is taken before the answer is stored, so workers at once keep no more than the limit; a journal of a
	// resumed run counts from where it is.
	private async Task<bool> TakeAsync(Guid runId, string stage, int max, CancellationToken cancellationToken)
	{
		var kept = _kept.GetOrAdd((runId, stage), _ => new Kept());
		if (!kept.Loaded)
		{
			var stored = await store.LastSeqAsync(runId, stage, cancellationToken).ConfigureAwait(false);
			lock (kept)
			{
				if (!kept.Loaded)
					(kept.Count, kept.Loaded) = (stored, true);
			}
		}

		lock (kept)
		{
			if (kept.Count >= max)
				return false;

			kept.Count++;
			return true;
		}
	}

	public static async Task AppendAsync(IKumoTransaction tx, (string Stage, NewJournalEntry Entry)? kept, CancellationToken cancellationToken)
	{
		if (kept is { } entry)
			await tx.AppendAsync(entry.Stage, [entry.Entry], cancellationToken).ConfigureAwait(false);
	}

	private sealed class Kept
	{
		public long Count { get; set; }

		public bool Loaded { get; set; }
	}
}
