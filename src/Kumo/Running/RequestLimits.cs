using System.Collections.Concurrent;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Microsoft.Extensions.Logging;

namespace Kumo.Running;

/// <summary>Keeps a site with <see cref="SiteOptions.MaxRequests"/> from taking more requests in a run; roughly, as workers count at once.</summary>
internal sealed partial class RequestLimits(IKumoStore store, IEnumerable<SiteOptions> sites, ILogger logger)
{
	private readonly Dictionary<string, int> _max = sites
		.Where(s => s.MaxRequests is not null)
		.ToDictionary(s => s.Name, s => s.MaxRequests!.Value, StringComparer.Ordinal);

	private readonly ConcurrentDictionary<string, byte> _reached = new(StringComparer.Ordinal);

	public async Task<IReadOnlyList<NewRequest>> TrimAsync(
		Guid runId,
		string site,
		IReadOnlyList<NewRequest> requests,
		CancellationToken cancellationToken)
	{
		if (requests.Count == 0 || !_max.TryGetValue(site, out var max))
			return requests;

		var room = max - (await store.CountAsync(runId, site, cancellationToken).ConfigureAwait(false)).Total;
		if (room >= requests.Count)
			return requests;

		if (_reached.TryAdd(site, 0))
			LogReached(logger, site, max);

		return [.. requests.Take(Math.Max(room, 0))];
	}

	[LoggerMessage(Level = LogLevel.Information, Message = "Site {Site} reached its {Max} requests for this run; further requests are dropped.")]
	private static partial void LogReached(ILogger logger, string site, int max);
}
