using Kumo.Abstractions.Http;

namespace Kumo.Fetching;

/// <summary>Sends a request the way the site's attempts go (interceptors, HTTP handlers, headers, user agent, timeout), outside the queue and the limiter.</summary>
public sealed class SiteHttp(IFetcher fetcher, IUserAgentProvider? agents = null)
{
	/// <param name="proxy">Null: direct.</param>
	public async Task<Response> FetchAsync(Request request, Proxy? proxy = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);

		var agent = agents is null ? null : await agents.GetUserAgentAsync(request, cancellationToken).ConfigureAwait(false);
		return await fetcher.FetchAsync(request, new FetchContext(proxy, agent), cancellationToken).ConfigureAwait(false);
	}
}
