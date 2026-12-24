using System.Collections.Concurrent;

namespace Kumo.Fetching;

/// <summary>Requests in flight through each proxy, shared by all sites and runs: a proxy's capacity is its own, not a site's.</summary>
internal sealed class ProxyGates
{
	private readonly ConcurrentDictionary<Uri, ConcurrencyGate> _proxies = new();

	public ConcurrencyGate For(Uri proxy) => _proxies.GetOrAdd(proxy, _ => new ConcurrencyGate());
}
