using Kumo.Abstractions.Http;

namespace Kumo.Fetching;

/// <summary>Per host: at most so many requests at once and so often, by the strictest of the sites that use the host; optionally per proxy too.</summary>
public sealed class DomainRateLimiter : IRequestLimiter
{
	private readonly SiteOptions _site;
	private readonly HostThrottles _hosts;
	private readonly DomainRateLimiterOptions _defaults;
	private readonly TimeProvider _time;

	internal DomainRateLimiter(SiteOptions site, HostThrottles hosts, DomainRateLimiterOptions defaults, TimeProvider time)
	{
		_site = site;
		_hosts = hosts;
		_defaults = defaults;
		_time = time;
	}

	public async ValueTask<IDisposable> AcquireAsync(Request request, FetchContext context, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(context);

		var host = HostOf(request);
		await host.EnterAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			// A pause may start while we wait, so check again after every wait.
			while (host.Reserve(_time.GetUtcNow(), context.Proxy?.Address, _site.ProxyRate, Random.Shared.NextDouble()) is { } wait)
				await Task.Delay(wait, _time, cancellationToken).ConfigureAwait(false);

			return new Release(host);
		}
		catch
		{
			host.Exit();
			throw;
		}
	}

	public void Report(Request request, FetchContext context, ResponseVerdict verdict)
	{
		ArgumentNullException.ThrowIfNull(context);
		HostOf(request).Report(context.Proxy?.Address, verdict, _time.GetUtcNow(), _defaults);
	}

	private HostThrottle HostOf(Request request)
	{
		ArgumentNullException.ThrowIfNull(request);

		var host = _hosts.For(request.Url.IdnHost);
		host.Tighten(_site.HostRate ?? _defaults.HostRate, _site.HostConcurrency ?? _defaults.MaxConcurrencyPerHost);
		return host;
	}

	private sealed class Release(HostThrottle host) : IDisposable
	{
		private int _released;

		public void Dispose()
		{
			if (Interlocked.Exchange(ref _released, 1) == 0)
				host.Exit();
		}
	}
}
