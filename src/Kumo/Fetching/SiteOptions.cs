using System.Net;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Rotation;

namespace Kumo.Fetching;

public sealed class SiteOptions
{
	private readonly List<Type> _classifiers = [];
	private readonly List<Request> _start = [];
	private readonly Dictionary<Type, int> _maxRequestsOf = [];

	public SiteOptions(string name)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		Name = name;
	}

	public string Name { get; }

	public IReadOnlyList<Request> StartRequests => _start;

	/// <summary>Replaces the network, e.g. with saved pages in tests.</summary>
	public Func<HttpMessageHandler>? HttpHandler { get; private set; }

	/// <summary>A request's own headers win.</summary>
	public IDictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

	public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

	/// <summary>Requests of this site in progress at once; what a host sees is limited by <see cref="HostRate"/> and <see cref="HostConcurrency"/>.</summary>
	public int Workers { get; set; } = 4;

	/// <summary>Blocks do not count.</summary>
	public int MaxAttempts { get; set; } = 5;

	public int MaxBlocked { get; set; } = 50;

	public long MaxBodyBytes { get; set; } = 32 * 1024 * 1024;

	public bool Cookies { get; set; } = true;

	/// <summary>Outlives handler rotation, so cookies are kept.</summary>
	public CookieContainer CookieContainer { get; } = new();

	public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(2);

	public TimeSpan RetryMaxDelay { get; set; } = TimeSpan.FromMinutes(10);

	public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

	public Type Fetcher { get; private set; } = typeof(HttpFetcher);

	/// <summary>Created for this site on every run; <see cref="DomainRateLimiter"/> keeps what hosts share in the process.</summary>
	public Type Limiter { get; private set; } = typeof(DomainRateLimiter);

	public Type RetryStrategy { get; private set; } = typeof(ExponentialRetryStrategy);

	/// <summary>How often requests to one host may start; when sites share a host, the strictest wins. Unset: <see cref="DomainRateLimiterOptions"/>.</summary>
	public Rate? HostRate { get; set; }

	/// <summary>Requests to one host at once; when sites share a host, the smallest wins. Unset: <see cref="DomainRateLimiterOptions"/>.</summary>
	public int? HostConcurrency
	{
		get;
		set
		{
			if (value is { } concurrency)
				ArgumentOutOfRangeException.ThrowIfLessThan(concurrency, 1);

			field = value;
		}
	}

	/// <summary>How often requests to one host may start through one proxy; a block through a proxy pauses only that proxy there.</summary>
	public Rate? ProxyRate { get; set; }

	/// <summary>At most this many requests in a run, e.g. for a trial run; the rest are dropped. Null: no limit.</summary>
	public int? MaxRequests
	{
		get;
		set
		{
			if (value is { } max)
				ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);

			field = value;
		}
	}

	internal IReadOnlyDictionary<Type, int> MaxRequestsByPage => _maxRequestsOf;

	/// <summary>At most this many requests of one page type in a run: a slice from top to bottom for a trial run.</summary>
	public SiteOptions MaxRequestsOf<TPage>(int max) where TPage : Page
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
		_maxRequestsOf[typeof(TPage)] = max;
		return this;
	}

	/// <summary>None: requests go direct.</summary>
	public Type? ProxyProvider { get; private set; }

	public string? ProxyFile { get; private set; }

	/// <summary>How long a proxy that was blocked, or gave no response while proxies are not checked, stays out of the rotation.</summary>
	public TimeSpan ProxyRest { get; set; } = TimeSpan.FromMinutes(5);

	/// <summary>Null: proxies are not checked.</summary>
	public ProxyCheckOptions? ProxyCheck { get; private set; }

	/// <summary>None: only a User-Agent from the headers is sent.</summary>
	public Type? UserAgentProvider { get; private set; }

	public string? UserAgentFile { get; private set; }

	/// <summary>Empty means <see cref="DefaultResponseClassifier"/> alone.</summary>
	public IReadOnlyList<Type> Classifiers => _classifiers;

	public TimeSpan LeaseFor => Timeout * 2 + TimeSpan.FromMinutes(1);

	public SiteOptions Start<TPage>(string url) where TPage : Page, new()
	{
		var request = Request.Get<TPage>(url);
		if (!request.Url.IsAbsoluteUri)
			throw new ArgumentException($"Start URL '{url}' must be absolute.", nameof(url));

		_start.Add(request);
		return this;
	}

	/// <summary>Any request to start from, e.g. a POST to an API; its URL must be absolute.</summary>
	public SiteOptions Start(Request request)
	{
		ArgumentNullException.ThrowIfNull(request);
		if (!request.Url.IsAbsoluteUri)
			throw new ArgumentException($"Start URL '{request.Url}' must be absolute.", nameof(request));

		_start.Add(request);
		return this;
	}

	public SiteOptions SetHttpHandler(Func<HttpMessageHandler> handler)
	{
		ArgumentNullException.ThrowIfNull(handler);
		HttpHandler = handler;
		return this;
	}

	public SiteOptions SetFetcher<TFetcher>() where TFetcher : class, IFetcher
	{
		Fetcher = typeof(TFetcher);
		return this;
	}

	public SiteOptions SetLimiter<TLimiter>() where TLimiter : class, IRequestLimiter
	{
		Limiter = typeof(TLimiter);
		return this;
	}

	public SiteOptions SetRetryStrategy<TStrategy>() where TStrategy : class, IRetryStrategy
	{
		RetryStrategy = typeof(TStrategy);
		return this;
	}

	/// <summary>Proxies by turns from a JSON file of objects with address, user and password; read when a run starts.</summary>
	public SiteOptions SetProxies(string file)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(file);
		ProxyFile = file;
		return SetProxyProvider<RotatingProxyProvider>();
	}

	/// <summary>Each proxy is checked by a GET of <paramref name="url"/> before it joins the rotation and after it gave no response; dead ones stay out.</summary>
	public SiteOptions CheckProxies(string url, Action<ProxyCheckOptions>? configure = null)
	{
		if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || !HttpProxyChecker.Accepts(address))
			throw new ArgumentException($"Proxy check URL '{url}' must be an absolute http or https URL.", nameof(url));

		return CheckProxies(new ProxyCheckOptions(typeof(HttpProxyChecker)) { Url = address }, configure);
	}

	/// <summary>Proxies checked by your own checker, made for each run from DI like the other parts of a site.</summary>
	public SiteOptions CheckProxies<TChecker>(Action<ProxyCheckOptions>? configure = null) where TChecker : class, IProxyChecker
	{
		if (typeof(TChecker) == typeof(HttpProxyChecker))
			throw new ArgumentException("HttpProxyChecker needs a URL; use CheckProxies(url).");

		return CheckProxies(new ProxyCheckOptions(typeof(TChecker)), configure);
	}

	public SiteOptions SetProxyProvider<TProvider>() where TProvider : class, IProxyProvider
	{
		ProxyProvider = typeof(TProvider);
		return this;
	}

	/// <summary>User agents by turns from a JSON array of strings; a User-Agent header of the site or request wins.</summary>
	public SiteOptions SetUserAgents(string file)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(file);
		UserAgentFile = file;
		return SetUserAgentProvider<RotatingUserAgentProvider>();
	}

	public SiteOptions SetUserAgentProvider<TProvider>() where TProvider : class, IUserAgentProvider
	{
		UserAgentProvider = typeof(TProvider);
		return this;
	}

	/// <summary>A chain of your own replaces the default: put <see cref="DefaultResponseClassifier"/> first to keep its table.</summary>
	public SiteOptions UseClassifier<TClassifier>() where TClassifier : class, IResponseClassifier
	{
		_classifiers.Add(typeof(TClassifier));
		return this;
	}

	internal void Validate()
	{
		if (ProxyCheck is null)
			return;

		if (ProxyProvider is null)
			throw new InvalidOperationException($"Site '{Name}' checks proxies but has none; set them with SetProxies(file).");

		if (!SiteComponents.Takes(ProxyProvider, typeof(IProxyChecker)))
			throw new InvalidOperationException($"Site '{Name}' checks proxies, but {ProxyProvider.Name} takes no IProxyChecker in its constructor.");
	}

	private SiteOptions CheckProxies(ProxyCheckOptions options, Action<ProxyCheckOptions>? configure)
	{
		configure?.Invoke(options);
		ProxyCheck = options;
		return this;
	}
}
