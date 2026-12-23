namespace Kumo.Abstractions.Http;

/// <summary>No proxy of a site is alive: every request would fail the same way, so the run stops.</summary>
public sealed class NoLiveProxyException : InvalidOperationException
{
	public NoLiveProxyException(string site, int proxies)
		: base($"Site '{site}' has no live proxy: none of its {proxies} passed the check.")
		=> Site = site;

	public string Site { get; }
}
