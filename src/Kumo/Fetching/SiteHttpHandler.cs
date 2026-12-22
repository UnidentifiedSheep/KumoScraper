using System.Net;

namespace Kumo.Fetching;

public static class SiteHttpHandler
{
	/// <summary>Decompression, redirects and the site's cookie container.</summary>
	public static SocketsHttpHandler Create(SiteOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);

		return new SocketsHttpHandler
		{
			AutomaticDecompression = DecompressionMethods.All,
			AllowAutoRedirect = true,
			MaxAutomaticRedirections = 10,
			UseCookies = options.Cookies,
			CookieContainer = options.CookieContainer,
			PooledConnectionLifetime = TimeSpan.FromMinutes(5),
		};
	}
}
