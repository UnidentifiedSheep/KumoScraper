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

internal static partial class SiteFetcherFactory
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

		// Disposed last made first: the proxy provider stops its checks before the checker and the fetcher they use go.
		var owned = new List<object>();
		try
		{
			var services = scope.ServiceProvider;
			var time = services.GetRequiredService<TimeProvider>();
			var logging = services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance;

			var agents = site.UserAgentProvider is { } agentProvider
				? Own(owned, SiteComponents.Create<IUserAgentProvider>(services, site, agentProvider))
				: null;
			if (agents is not null)
				await agents.InitializeAsync(cancellationToken).ConfigureAwait(false);

			var fetcher = Own(owned, site.Fetcher == typeof(HttpFetcher)
				? new HttpFetcher(services.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName(pipeline, site)), site, time)
				: SiteComponents.Create<IFetcher>(services, site, site.Fetcher));
			var interceptors = new List<IFetchInterceptor>();
			foreach (var type in site.Interceptors)
				interceptors.Add(Own(owned, SiteComponents.Create<IFetchInterceptor>(services, site, type)));

			var chain = new FetchChain(interceptors, fetcher);
			var proxies = await ProxiesAsync(services, site, new SiteHttp(chain, agents), owned, cancellationToken).ConfigureAwait(false);
			var context = new DirectContext(services.GetRequiredService<IKumoStore>(), failures, time, site.PollInterval);
			var sinks = Own(owned, await DirectSinks.CreateAsync(root, direct.Where(s => s.Direct && s.Source.Site == site.Name), context).ConfigureAwait(false));
			var classifiers = ResponseClassifiers.Create(services, site);
			owned.AddRange(classifiers);
			var retries = Own(owned, SiteComponents.Create<IRetryStrategy>(services, site, site.RetryStrategy));
			var defaults = services.GetRequiredService<DomainRateLimiterOptions>();
			var limiter = Own(owned, site.Limiter == typeof(DomainRateLimiter)
				? new DomainRateLimiter(site, services.GetRequiredService<HostThrottles>(), defaults, time, services.GetRequiredService<ProxyGates>())
				: SiteComponents.Create<IRequestLimiter>(services, site, site.Limiter));

			owned.Reverse();
			return new SiteFetcher(
				site,
				chain,
				classifiers,
				limiter,
				retries,
				services.GetRequiredService<VerdictDispatcher>(),
				services.GetRequiredService<IKumoStore>(),
				time,
				logging.CreateLogger<SiteFetcher>(),
				[.. owned, scope],
				failures,
				proxies,
				agents,
				WorkersFor(site, defaults, proxies, logging.CreateLogger(typeof(SiteFetcherFactory))),
				sinks);
		}
		catch
		{
			owned.Reverse();
			await owned.DisposeAllAsync().ConfigureAwait(false);
			await scope.DisposeAsync().ConfigureAwait(false);
			throw;
		}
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

	/// <summary>Workers beyond what the proxies take at once would only wait, and their leases with them.</summary>
	internal static int WorkersFor(SiteOptions site, DomainRateLimiterOptions defaults, IProxyProvider? proxies, ILogger logger)
	{
		var workers = Workers(site, defaults);
		if (site.ProxyConcurrency is not { } perProxy || proxies is not Rotation<Proxy> { Count: > 0 and var count })
			return workers;

		var fit = (int)Math.Min((long)count * perProxy, int.MaxValue);
		if (fit >= workers)
			return workers;

		LogWorkersCapped(logger, site.Name, fit, count, perProxy);
		return fit;
	}

	private static async Task<IProxyProvider?> ProxiesAsync(
		IServiceProvider services,
		SiteOptions site,
		SiteHttp http,
		List<object> owned,
		CancellationToken cancellationToken)
	{
		if (site.ProxyProvider is not { } type)
			return null;

		var checker = site.ProxyCheck switch
		{
			null => null,
			{ Url: { } url } => Own(owned, (IProxyChecker)new HttpProxyChecker(url, http)),
			var check => Own(owned, SiteComponents.Create<IProxyChecker>(services, site, check.Checker, http)),
		};
		var proxies = Own(owned, checker is null
			? SiteComponents.Create<IProxyProvider>(services, site, type)
			: SiteComponents.Create<IProxyProvider>(services, site, type, checker));
		await proxies.InitializeAsync(cancellationToken).ConfigureAwait(false);
		return proxies;
	}

	private static T Own<T>(List<object> owned, T component)
		where T : notnull
	{
		owned.Add(component);
		return component;
	}

	[LoggerMessage(Level = LogLevel.Information, Message = "Site {Site} runs {Workers} workers: its {Proxies} proxies take {PerProxy} requests each at once.")]
	private static partial void LogWorkersCapped(ILogger logger, string site, int workers, int proxies, int perProxy);
}
