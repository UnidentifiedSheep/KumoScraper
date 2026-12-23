using System.Net;
using Kumo.Abstractions.Http;
using Kumo.Fetching;

namespace Kumo.Rotation;

/// <summary>Alive when a GET of the check URL through the proxy is answered, except with 407 or 5xx, which a proxy gives when it cannot get through.</summary>
public sealed class HttpProxyChecker : IProxyChecker, IDisposable
{
	private readonly Uri _url;
	private readonly HttpClient _client;

	public HttpProxyChecker(SiteOptions site)
		: this(site, new SocketsHttpHandler { Proxy = new ContextProxy(), UseProxy = true, UseCookies = false, AllowAutoRedirect = false })
	{
	}

	internal HttpProxyChecker(SiteOptions site, HttpMessageHandler handler)
	{
		ArgumentNullException.ThrowIfNull(site);

		_url = site.ProxyCheck?.Url
			?? throw new ArgumentException($"Site '{site.Name}' has no proxy check URL; set it with CheckProxies(url).", nameof(site));
		_client = new HttpClient(handler) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
	}

	public async ValueTask<bool> IsAliveAsync(Proxy proxy, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(proxy);

		ContextProxy.Current = proxy;
		using var request = new HttpRequestMessage(HttpMethod.Get, _url);

		// A fresh connection each time: a pooled one could outlive the proxy.
		request.Headers.ConnectionClose = true;
		using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
		return response.StatusCode != HttpStatusCode.ProxyAuthenticationRequired && (int)response.StatusCode < 500;
	}

	public void Dispose() => _client.Dispose();
}
