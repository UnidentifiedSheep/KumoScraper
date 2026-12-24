using System.Collections.Concurrent;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Microsoft.Extensions.Logging;

namespace Kumo.Running;

/// <summary>Keeps a site to <see cref="SiteOptions.MaxRequests"/> and its limits per page type in a run; roughly, as workers count at once.</summary>
/// <param name="launch">Limits of this launch on top of the sites' own; the smaller wins.</param>
internal sealed partial class RequestLimits(IKumoStore store, IEnumerable<SiteOptions> sites, ILogger logger, RunOptions? launch = null)
{
	private const int ScanLimit = 1_000_000;

	private readonly Dictionary<string, SiteLimits> _sites = sites
		.Select(s => SiteLimits.Of(s, launch))
		.Where(s => s.MaxRequests is not null || s.MaxRequestsByPage.Count > 0)
		.ToDictionary(s => s.Name, StringComparer.Ordinal);

	private readonly ConcurrentDictionary<string, Lazy<Task<Counts>>> _counts = new(StringComparer.Ordinal);
	private readonly ConcurrentDictionary<string, byte> _reached = new(StringComparer.Ordinal);

	public async Task<IReadOnlyList<NewRequest>> TrimAsync(
		Guid runId,
		string site,
		IReadOnlyList<NewRequest> requests,
		CancellationToken cancellationToken)
	{
		if (requests.Count == 0 || !_sites.TryGetValue(site, out var options))
			return requests;

		var room = options.MaxRequests is { } max
			? max - (await store.CountAsync(runId, site, cancellationToken).ConfigureAwait(false)).Total
			: int.MaxValue;
		var byPage = options.MaxRequestsByPage.Count > 0 ? await CountsAsync(runId, site).ConfigureAwait(false) : null;

		var accepted = new List<NewRequest>(requests.Count);
		foreach (var request in requests)
		{
			if (accepted.Count >= room)
			{
				Reached(site, null, options.MaxRequests!.Value);
				break;
			}

			var page = request.Request.PageType;
			if (byPage is not null
				&& options.MaxRequestsByPage.TryGetValue(page, out var limit)
				&& !byPage.TryTake(page, RequestFingerprint.Compute(request.Request), limit))
			{
				Reached(site, page, limit);
				continue;
			}

			accepted.Add(request);
		}

		return accepted;
	}

	// A failed count is not kept, so the next request counts again.
	private async Task<Counts> CountsAsync(Guid runId, string site)
	{
		var counting = _counts.GetOrAdd(site, _ => new Lazy<Task<Counts>>(() => CountAsync(runId, site)));
		try
		{
			return await counting.Value.ConfigureAwait(false);
		}
		catch
		{
			_counts.TryRemove(KeyValuePair.Create(site, counting));
			throw;
		}
	}

	// After a resume the queue already holds requests of the run: they count.
	private async Task<Counts> CountAsync(Guid runId, string site)
	{
		var limited = _sites[site].MaxRequestsByPage;
		var counts = new Counts();
		foreach (var status in Enum.GetValues<RequestStatus>())
		{
			foreach (var queued in await store.ListRequestsAsync(runId, site, status, ScanLimit, CancellationToken.None).ConfigureAwait(false))
			{
				if (limited.ContainsKey(queued.Request.PageType))
					counts.Add(queued.Request.PageType, queued.Fingerprint);
			}
		}

		return counts;
	}

	private void Reached(string site, Type? page, int max)
	{
		if (!_reached.TryAdd($"{site}/{page?.FullName}", 0))
			return;

		if (page is null)
			LogReached(logger, site, max);
		else
			LogReachedOf(logger, site, max, page.Name);
	}

	private sealed record SiteLimits(string Name, int? MaxRequests, IReadOnlyDictionary<Type, int> MaxRequestsByPage)
	{
		public static SiteLimits Of(SiteOptions site, RunOptions? launch)
		{
			var byPage = new Dictionary<Type, int>(site.MaxRequestsByPage);
			foreach (var (page, max) in launch?.Limits ?? new Dictionary<Type, int>())
				byPage[page] = byPage.TryGetValue(page, out var own) ? Math.Min(own, max) : max;

			var total = (site.MaxRequests, launch?.MaxRequests) switch
			{
				({ } own, { } run) => Math.Min(own, run),
				var (own, run) => own ?? run,
			};
			return new SiteLimits(site.Name, total, byPage);
		}
	}

	[LoggerMessage(Level = LogLevel.Information, Message = "Site {Site} reached its {Max} requests for this run; further requests are dropped.")]
	private static partial void LogReached(ILogger logger, string site, int max);

	[LoggerMessage(Level = LogLevel.Information, Message = "Site {Site} reached its {Max} requests of {Page} for this run; further ones are dropped.")]
	private static partial void LogReachedOf(ILogger logger, string site, int max, string page);

	// By fingerprint: a duplicate, or a batch retried after a failed commit, takes no second place.
	private sealed class Counts
	{
		private readonly Dictionary<Type, HashSet<string>> _taken = [];

		public void Add(Type page, string fingerprint)
		{
			lock (_taken)
				Of(page).Add(fingerprint);
		}

		public bool TryTake(Type page, string fingerprint, int limit)
		{
			lock (_taken)
			{
				var taken = Of(page);
				return taken.Contains(fingerprint) || (taken.Count < limit && taken.Add(fingerprint));
			}
		}

		private HashSet<string> Of(Type page)
		{
			if (!_taken.TryGetValue(page, out var taken))
				_taken[page] = taken = new HashSet<string>(StringComparer.Ordinal);

			return taken;
		}
	}
}
