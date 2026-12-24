using Kumo.Abstractions.Http;
using Kumo.Fetching;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kumo.Rotation;

/// <summary>Proxies by turns; one that was blocked rests for <see cref="SiteOptions.ProxyRest"/>, one that gave no response too, unless proxies are checked.</summary>
/// <param name="checker">Used when the site checks its proxies (<see cref="SiteOptions.CheckProxies(string, Action{ProxyCheckOptions}?)"/>).</param>
public class RotatingProxyProvider(
	IProxyLoader<RotatingProxyProvider> loader,
	SiteOptions site,
	TimeProvider time,
	IProxyChecker? checker = null,
	ILogger<RotatingProxyProvider>? logger = null) : Rotation<Proxy>(time), IProxyProvider, IAsyncDisposable
{
	private readonly ProxyHealth? _health = site.ProxyCheck is { } check
		? new ProxyHealth(
			checker ?? throw new ArgumentNullException(nameof(checker), $"Site '{site.Name}' checks proxies, so it needs a checker."),
			check,
			site.Name,
			time,
			(ILogger?)logger ?? NullLogger.Instance)
		: null;

	/// <summary>With checks, until the first proxy is alive; with none alive, after <see cref="ProxyCheckOptions.WaitForLive"/>, the run fails.</summary>
	public virtual async ValueTask InitializeAsync(CancellationToken cancellationToken)
	{
		var proxies = await loader.LoadAsync(new RotationSource(site.Name, site.ProxyFile), cancellationToken).ConfigureAwait(false);
		Replace(proxies);
		if (_health is null)
			return;

		_health.Start(proxies);
		await NextAliveAsync(cancellationToken).ConfigureAwait(false);
	}

	/// <summary>As things stand now.</summary>
	public ProxyCounts Counts
	{
		get
		{
			int alive = 0, resting = 0, dead = 0, checking = 0;
			foreach (var proxy in Items)
			{
				if (_health is { } health && !health.IsAlive(proxy))
				{
					if (health.IsDead(proxy))
						dead++;
					else
						checking++;
				}
				else if (IsResting(proxy))
				{
					resting++;
				}
				else
				{
					alive++;
				}
			}

			return new ProxyCounts(alive, resting, dead, checking);
		}
	}

	public virtual async ValueTask<Proxy> GetProxyAsync(Request request, CancellationToken cancellationToken)
		=> _health is null ? Next() : await NextAliveAsync(cancellationToken).ConfigureAwait(false);

	public virtual void Report(Proxy proxy, FetchOutcome outcome)
	{
		ArgumentNullException.ThrowIfNull(proxy);
		ArgumentNullException.ThrowIfNull(outcome);

		if (outcome.Verdict.Kind == ResponseVerdictKind.Blocked)
		{
			Rest(proxy, site.ProxyRest);
			return;
		}

		// No response at all is the proxy's fault far more often than the site's; a body over the limit is not.
		if (outcome.Response is not null || outcome.Error is InvalidDataException)
			return;

		if (_health is null)
			Rest(proxy, site.ProxyRest);
		else
			_health.Suspect(proxy);
	}

	public async ValueTask DisposeAsync()
	{
		if (_health is not null)
			await _health.DisposeAsync().ConfigureAwait(false);

		GC.SuppressFinalize(this);
	}

	// While a check may still bring a proxy in, waits for it; with none left, for a recheck, up to WaitForLive.
	private async Task<Proxy> NextAliveAsync(CancellationToken cancellationToken)
	{
		var health = _health!;
		var wait = site.ProxyCheck!.WaitForLive;
		while (true)
		{
			var changed = health.Changed;
			if (TryNext(health.IsAlive, out var proxy))
				return proxy;

			if (health.HasPendingChecks)
			{
				await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
				continue;
			}

			var left = wait <= TimeSpan.Zero ? TimeSpan.Zero : health.Starve() + wait - Time.GetUtcNow();
			if (left <= TimeSpan.Zero)
				return TryNext(health.IsAlive, out proxy) ? proxy : throw new NoLiveProxyException(site.Name, Count);

			try
			{
				await changed.WaitAsync(left, Time, cancellationToken).ConfigureAwait(false);
			}
			catch (TimeoutException)
			{
				// Looked at once more above, then the run fails.
			}
		}
	}
}
