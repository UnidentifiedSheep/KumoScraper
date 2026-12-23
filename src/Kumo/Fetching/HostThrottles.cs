using System.Collections.Concurrent;

namespace Kumo.Fetching;

/// <summary>Every host the process talks to, shared by all sites and runs: politeness is owed to the server, not to a site.</summary>
internal sealed class HostThrottles
{
	private readonly ConcurrentDictionary<string, HostThrottle> _hosts = new(StringComparer.OrdinalIgnoreCase);

	public HostThrottle For(string host) => _hosts.GetOrAdd(host, _ => new HostThrottle());
}
