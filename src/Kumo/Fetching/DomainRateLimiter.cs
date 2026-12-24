using Kumo.Abstractions.Http;

namespace Kumo.Fetching;

/// <summary>Per host: at most so many requests at once and so often, by the strictest of the sites that use the host; optionally per proxy too.</summary>
public sealed class DomainRateLimiter : IRequestLimiter
{
	private readonly SiteOptions _site;
	private readonly HostThrottles _hosts;
	private readonly ProxyGates _proxies;
	private readonly DomainRateLimiterOptions _defaults;
	private readonly TimeProvider _time;

	internal DomainRateLimiter(SiteOptions site, HostThrottles hosts, DomainRateLimiterOptions defaults, TimeProvider time, ProxyGates? proxies = null)
	{
		_site = site;
		_hosts = hosts;
		_proxies = proxies ?? new ProxyGates();
		_defaults = defaults;
		_time = time;
	}

	public async ValueTask<IDisposable> AcquireAsync(Request request, FetchContext context, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(context);

		var host = HostOf(request);

		// The proxy first: it is chosen already, and a place on the host is not held while the proxy is busy.
		var proxy = ProxyOf(context);
		if (proxy is not null)
			await proxy.EnterAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			await host.EnterAsync(cancellationToken).ConfigureAwait(false);
		}
		catch
		{
			proxy?.Exit();
			throw;
		}

		try
		{
			// A pause may start while we wait, so check again after every wait.
			while (host.Reserve(_time.GetUtcNow(), context.Proxy?.Address, _site.ProxyRate, Random.Shared.NextDouble()) is { } wait)
				await Task.Delay(wait, _time, cancellationToken).ConfigureAwait(false);

			return new Release(host, proxy);
		}
		catch
		{
			host.Exit();
			proxy?.Exit();
			throw;
		}
	}

	public void Report(Request request, FetchContext context, ResponseVerdict verdict)
	{
		ArgumentNullException.ThrowIfNull(context);
		HostOf(request).Report(context.Proxy?.Address, verdict, _time.GetUtcNow(), _defaults);
	}

	// No answer at all says the proxy is overloaded; a body over the limit or any status does not.
	public void Report(FetchContext context, FetchOutcome outcome)
	{
		ArgumentNullException.ThrowIfNull(context);
		ArgumentNullException.ThrowIfNull(outcome);

		Report(outcome.Request, context, outcome.Verdict);
		if (_site.AdaptiveProxyConcurrency && ProxyOf(context) is { } proxy)
			proxy.Adapt(answered: outcome.Response is not null || outcome.Error is InvalidDataException);
	}

	private HostThrottle HostOf(Request request)
	{
		ArgumentNullException.ThrowIfNull(request);

		var host = _hosts.For(request.Url.IdnHost);
		host.Tighten(_site.HostRate ?? _defaults.HostRate, _site.HostConcurrency ?? _defaults.MaxConcurrencyPerHost);
		return host;
	}

	private ConcurrencyGate? ProxyOf(FetchContext context)
	{
		if (context.Proxy is not { } proxy || _site.ProxyConcurrency is not { } limit)
			return null;

		var gate = _proxies.For(proxy.Address);
		gate.Tighten(limit);
		return gate;
	}

	private sealed class Release(HostThrottle host, ConcurrencyGate? proxy) : IDisposable
	{
		private int _released;

		public void Dispose()
		{
			if (Interlocked.Exchange(ref _released, 1) != 0)
				return;

			host.Exit();
			proxy?.Exit();
		}
	}
}
