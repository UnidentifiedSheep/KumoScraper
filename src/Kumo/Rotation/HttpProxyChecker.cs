using System.Net;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Fetching;

namespace Kumo.Rotation;

/// <summary>Alive when a GET of the check URL through the proxy is answered, except with 407 or 5xx, which a proxy gives when it cannot get through.</summary>
public sealed class HttpProxyChecker : IProxyChecker
{
	private readonly Request _check;
	private readonly SiteHttp _http;

	/// <param name="url">Absolute http or https; with an https site take an https URL, so the check goes the way requests go.</param>
	/// <param name="http">The site's way of sending, so the check carries its headers and user agent.</param>
	public HttpProxyChecker(Uri url, SiteHttp http)
	{
		ArgumentNullException.ThrowIfNull(url);
		ArgumentNullException.ThrowIfNull(http);
		if (!Accepts(url))
			throw new ArgumentException($"Proxy check URL '{url}' must be an absolute http or https URL.", nameof(url));

		_check = Request.Get<CheckPage>(url);
		_http = http;
	}

	public async ValueTask<bool> IsAliveAsync(Proxy proxy, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(proxy);

		var response = await _http.FetchAsync(_check, proxy, cancellationToken).ConfigureAwait(false);
		return response.StatusCode != (int)HttpStatusCode.ProxyAuthenticationRequired && response.StatusCode < 500;
	}

	internal static bool Accepts(Uri url) => url.IsAbsoluteUri && url.Scheme is "http" or "https";

	/// <summary>The page type of a check, which no step reads.</summary>
	public sealed class CheckPage : Page;
}
