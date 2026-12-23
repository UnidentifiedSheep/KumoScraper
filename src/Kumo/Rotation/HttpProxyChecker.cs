using System.Net;
using Kumo.Abstractions.Http;
using Kumo.Fetching;

namespace Kumo.Rotation;

/// <summary>Alive when a GET of the check URL through the proxy is answered, except with 407 or 5xx, which a proxy gives when it cannot get through.</summary>
public sealed class HttpProxyChecker : IProxyChecker, IDisposable
{
	private readonly Uri _url;
	private readonly HttpClient _client;

	/// <param name="url">Absolute http or https; with an https site take an https URL, so the check goes the way requests go.</param>
	public HttpProxyChecker(Uri url)
		: this(url, new SocketsHttpHandler { Proxy = new ContextProxy(), UseProxy = true, UseCookies = false, AllowAutoRedirect = false })
	{
	}

	internal HttpProxyChecker(Uri url, HttpMessageHandler handler)
	{
		ArgumentNullException.ThrowIfNull(url);
		if (!Accepts(url))
			throw new ArgumentException($"Proxy check URL '{url}' must be an absolute http or https URL.", nameof(url));

		_url = url;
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

	internal static bool Accepts(Uri url) => url.IsAbsoluteUri && url.Scheme is "http" or "https";
}
