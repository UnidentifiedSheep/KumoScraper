using Kumo.Failures;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;
using Kumo.Fetching.Verdicts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kumo.Fetching;

internal static class SiteFetcherFactory
{
	public static string HttpClientName(string pipeline, SiteOptions site) => $"kumo:{pipeline}:{site.Name}";

	/// <summary>The fetcher's components come from its own DI scope, disposed with it.</summary>
	public static async Task<SiteFetcher> CreateAsync(IServiceProvider root, string pipeline, SiteOptions site, FailurePolicy failures)
	{
		// A run is a session of its own: cookies of the previous run are dropped; the container outlives handler rotation.
		foreach (var cookie in site.CookieContainer.GetAllCookies().Cast<System.Net.Cookie>())
			cookie.Expired = true;

		var scope = root.CreateAsyncScope();
		try
		{
			return Create(scope.ServiceProvider, pipeline, site, failures, scope);
		}
		catch
		{
			await scope.DisposeAsync().ConfigureAwait(false);
			throw;
		}
	}

	private static SiteFetcher Create(IServiceProvider services, string pipeline, SiteOptions site, FailurePolicy failures, AsyncServiceScope scope)
	{
		var time = services.GetRequiredService<TimeProvider>();
		var fetcher = site.Fetcher == typeof(HttpFetcher)
			? new HttpFetcher(services.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName(pipeline, site)), site, time)
			: SiteComponents.Create<IFetcher>(services, site, site.Fetcher);
		var classifiers = ResponseClassifiers.Create(services, site);
		var retries = SiteComponents.Create<IRetryStrategy>(services, site, site.RetryStrategy);

		return new SiteFetcher(
			site,
			fetcher,
			classifiers,
			(IRequestLimiter)services.GetRequiredService(site.Limiter),
			retries,
			services.GetRequiredService<VerdictDispatcher>(),
			services.GetRequiredService<IKumoStore>(),
			time,
			(services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance).CreateLogger<SiteFetcher>(),
			[fetcher, .. classifiers, retries, scope],
			failures);
	}
}
