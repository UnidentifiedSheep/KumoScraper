using Kumo.Abstractions.Http;

namespace Kumo.Fetching;

/// <summary>What <see cref="HttpFetcher"/> puts into <see cref="HttpRequestMessage.Options"/> for the site's HTTP handlers.</summary>
public static class KumoHttp
{
	/// <summary>The request as the interceptors left it, with its Meta and page type.</summary>
	public static readonly HttpRequestOptionsKey<Request> Request = new("Kumo.Request");

	/// <summary>Absent when the request goes direct.</summary>
	public static readonly HttpRequestOptionsKey<Proxy> Proxy = new("Kumo.Proxy");

	public static readonly HttpRequestOptionsKey<string> Site = new("Kumo.Site");

	/// <summary>Scheme, host and port, never the user or password.</summary>
	public static string Describe(Proxy proxy)
	{
		ArgumentNullException.ThrowIfNull(proxy);
		return proxy.Address.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
	}
}
