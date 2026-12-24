namespace Kumo.Fetching;

/// <summary>How long answers of each host took since the last look.</summary>
internal sealed class LatencyMeter
{
	private readonly Lock _lock = new();
	private Dictionary<string, (TimeSpan Total, int Answers)> _hosts = new(StringComparer.OrdinalIgnoreCase);

	public void Record(string host, TimeSpan elapsed)
	{
		lock (_lock)
		{
			var (total, answers) = _hosts.GetValueOrDefault(host);
			_hosts[host] = (total + elapsed, answers + 1);
		}
	}

	/// <summary>Busiest host first; the next look starts from nothing.</summary>
	public IReadOnlyList<HostLatency> Take()
	{
		Dictionary<string, (TimeSpan Total, int Answers)> taken;
		lock (_lock)
		{
			taken = _hosts;
			_hosts = new(StringComparer.OrdinalIgnoreCase);
		}

		return [.. taken.OrderByDescending(h => h.Value.Answers).Select(h => new HostLatency(h.Key, h.Value.Total / h.Value.Answers, h.Value.Answers))];
	}
}

internal sealed record HostLatency(string Host, TimeSpan Average, int Answers);

/// <summary>What only the running fetcher knows: its proxies now and how fast hosts answer.</summary>
internal sealed record SiteLive(Rotation.ProxyCounts? Proxies, IReadOnlyList<HostLatency> Latency);
