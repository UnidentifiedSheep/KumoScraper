using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;
using Kumo.Failures;
using Kumo.Fetching.Verdicts;
using Kumo.Pipelines;
using Kumo.Rotation;
using Kumo.Running;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kumo.Fetching;

internal static class SiteFetcherFactory
{
	public static string HttpClientName(string pipeline, SiteOptions site) => $"kumo:{pipeline}:{site.Name}";

	/// <summary>The fetcher's components come from its own DI scope, disposed with it; proxy and user agent lists load here.</summary>
	/// <param name="direct">Steps of the pipeline; those that are direct sinks of this site get its pages.</param>
	public static async Task<SiteFetcher> CreateAsync(
		IServiceProvider root,
		string pipeline,
		SiteOptions site,
		IEnumerable<StepDefinition> direct,
		FailurePolicy failures,
		CancellationToken cancellationToken)
	{
		// A run is a session of its own: cookies of the previous run are dropped; the container outlives handler rotation.
		foreach (var cookie in site.CookieContainer.GetAllCookies().Cast<System.Net.Cookie>())
			cookie.Expired = true;

		var scope = root.CreateAsyncScope();
		IProxyProvider? proxies = null;
		IProxyChecker? checker = null;
		IUserAgentProvider? agents = null;
		DirectSinks? sinks = null;
		try
		{
			var services = scope.ServiceProvider;
			if (site.ProxyProvider is { } proxyProvider)
			{
				checker = site.ProxyCheck switch
				{
					null => null,
					{ Url: { } url } => new HttpProxyChecker(url),
					var check => SiteComponents.Create<IProxyChecker>(services, site, check.Checker),
				};
				proxies = checker is null
					? SiteComponents.Create<IProxyProvider>(services, site, proxyProvider)
					: SiteComponents.Create<IProxyProvider>(services, site, proxyProvider, checker);
				await proxies.InitializeAsync(cancellationToken).ConfigureAwait(false);
			}

			if (site.UserAgentProvider is { } userAgentProvider)
			{
				agents = SiteComponents.Create<IUserAgentProvider>(services, site, userAgentProvider);
				await agents.InitializeAsync(cancellationToken).ConfigureAwait(false);
			}

			sinks = await DirectSinks.CreateAsync(root, direct.Where(s => s.Direct && s.Source.Site == site.Name)).ConfigureAwait(false);
			return Create(services, pipeline, site, failures, scope, proxies, checker, agents, sinks);
		}
		catch
		{
			// The provider first: it stops its checks before the checker goes.
			await new object?[] { proxies, checker, agents, sinks }.OfType<object>().DisposeAllAsync().ConfigureAwait(false);
			await scope.DisposeAsync().ConfigureAwait(false);
			throw;
		}
	}

	private static SiteFetcher Create(
		IServiceProvider services,
		string pipeline,
		SiteOptions site,
		FailurePolicy failures,
		AsyncServiceScope scope,
		IProxyProvider? proxies,
		IProxyChecker? checker,
		IUserAgentProvider? agents,
		DirectSinks sinks)
	{
		var time = services.GetRequiredService<TimeProvider>();
		var fetcher = site.Fetcher == typeof(HttpFetcher)
			? new HttpFetcher(services.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName(pipeline, site)), site, time)
			: SiteComponents.Create<IFetcher>(services, site, site.Fetcher);
		var classifiers = ResponseClassifiers.Create(services, site);
		var retries = SiteComponents.Create<IRetryStrategy>(services, site, site.RetryStrategy);
		var defaults = services.GetRequiredService<DomainRateLimiterOptions>();
		var limiter = site.Limiter == typeof(DomainRateLimiter)
			? new DomainRateLimiter(site, services.GetRequiredService<HostThrottles>(), defaults, time)
			: SiteComponents.Create<IRequestLimiter>(services, site, site.Limiter);

		return new SiteFetcher(
			site,
			fetcher,
			classifiers,
			limiter,
			retries,
			services.GetRequiredService<VerdictDispatcher>(),
			services.GetRequiredService<IKumoStore>(),
			time,
			(services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance).CreateLogger<SiteFetcher>(),
			[fetcher, .. classifiers, retries, limiter, .. new object?[] { proxies, checker, agents }.OfType<object>(), sinks, scope],
			failures,
			proxies,
			agents,
			Workers(site, defaults),
			sinks);
	}

	/// <summary>With a slow pace a leased request waits for those before it; workers beyond what fits into a lease would lose theirs.</summary>
	internal static int Workers(SiteOptions site, DomainRateLimiterOptions defaults)
	{
		var rate = site.HostRate ?? defaults.HostRate;
		var longest = rate.Interval * (1 + rate.Jitter);
		if (site.Limiter != typeof(DomainRateLimiter) || longest <= TimeSpan.Zero)
			return site.Workers;

		var fit = 1 + (int)Math.Floor((site.LeaseFor - site.Timeout) / longest);
		return Math.Min(site.Workers, fit);
	}
}
