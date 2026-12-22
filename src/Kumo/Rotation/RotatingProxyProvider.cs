using Kumo.Abstractions.Http;
using Kumo.Fetching;

namespace Kumo.Rotation;

/// <summary>Proxies by turns; one that was blocked or gave no response rests for <see cref="SiteOptions.ProxyRest"/>.</summary>
public class RotatingProxyProvider(IProxyLoader<RotatingProxyProvider> loader, SiteOptions site, TimeProvider time)
	: Rotation<Proxy>(time), IProxyProvider
{
	public virtual async ValueTask InitializeAsync(CancellationToken cancellationToken)
		=> Replace(await loader.LoadAsync(new RotationSource(site.Name, site.ProxyFile), cancellationToken).ConfigureAwait(false));

	public virtual ValueTask<Proxy> GetProxyAsync(Request request, CancellationToken cancellationToken) => ValueTask.FromResult(Next());

	public virtual void Report(Proxy proxy, FetchOutcome outcome)
	{
		ArgumentNullException.ThrowIfNull(proxy);
		ArgumentNullException.ThrowIfNull(outcome);

		// No response at all is the proxy's fault far more often than the site's; a body over the limit is not.
		if (outcome.Verdict.Kind == ResponseVerdictKind.Blocked || outcome.Response is null && outcome.Error is not InvalidDataException)
			Rest(proxy, site.ProxyRest);
	}
}
