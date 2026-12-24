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
	private readonly List<Type> _interceptors = [];
	private readonly List<Func<IServiceProvider, DelegatingHandler>> _httpHandlers = [];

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

	/// <summary>User-Agent, Accept and Accept-Language as a desktop browser sends them, under every header set elsewhere and a rotated user agent.</summary>
	public bool BrowserHeaders { get; set; } = true;

	/// <summary>Around each attempt, the first outermost; made for each run from DI like the other parts of a site.</summary>
	public IReadOnlyList<Type> Interceptors => _interceptors;

	/// <summary>HTTP handlers of the site's client, the first outermost; made by <see cref="IHttpClientFactory"/>, which keeps them across runs.</summary>
	public IReadOnlyList<Func<IServiceProvider, DelegatingHandler>> HttpHandlers => _httpHandlers;

	public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

	/// <summary>Requests of this site in progress at once; what a host sees is limited by <see cref="HostRate"/> and <see cref="HostConcurrency"/>.</summary>
	public int Workers { get; set; } = 4;

	/// <summary>Blocks do not count.</summary>
	public int MaxAttempts { get; set; } = 5;

	/// <summary>Taken for requests as they are queued, so a change applies to those queued after it.</summary>
	public QueueOrder QueueOrder { get; set; } = QueueOrder.ChildrenFirst;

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

	/// <summary>With <see cref="ProxyConcurrency"/>: a proxy that misses an answer gets half as many requests at once, each answer gives one back, up to <see cref="ProxyConcurrency"/>.</summary>
	public bool AdaptiveProxyConcurrency { get; set; }

	/// <summary>Requests through one proxy at once, to any host; when sites share a proxy, the smallest wins. Workers beyond what the proxies take are not started.</summary>
	public int? ProxyConcurrency
	{
		get;
		set
		{
			if (value is { } concurrency)
				ArgumentOutOfRangeException.ThrowIfLessThan(concurrency, 1);

			field = value;
		}
	}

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

	public SiteOptions Intercept<TInterceptor>() where TInterceptor : class, IFetchInterceptor
	{
		_interceptors.Add(typeof(TInterceptor));
		return this;
	}

	/// <summary>From DI, with these options when its constructor takes them; it lives as long as the factory keeps the handler chain, so it holds no run state.</summary>
	public SiteOptions AddHttpHandler<THandler>() where THandler : DelegatingHandler
		=> AddHttpHandler(services => SiteComponents.Create<THandler>(services, this, typeof(THandler)));

	/// <summary>A handler of your own making, e.g. one from a package.</summary>
	public SiteOptions AddHttpHandler(Func<IServiceProvider, DelegatingHandler> create)
	{
		ArgumentNullException.ThrowIfNull(create);
		_httpHandlers.Add(create);
		return this;
	}

	internal (Func<Response, bool> Which, int Max)? KeptRejected { get; private set; }

	/// <summary>Answers turned away (rejected, failed, given up on) are kept with body and headers in a journal of their own, up to <paramref name="max"/> of each page type per run.</summary>
	/// <param name="which">Null: every one.</param>
	public SiteOptions KeepRejected(Func<Response, bool>? which = null, int max = 100)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
		KeptRejected = (which ?? (_ => true), max);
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
		if (AdaptiveProxyConcurrency && ProxyConcurrency is null)
			throw new InvalidOperationException($"Site '{Name}' adapts its proxy concurrency but sets no ProxyConcurrency to adapt beneath.");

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
