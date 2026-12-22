using Kumo.Abstractions.Http;
using Kumo.Fetching;

namespace Kumo.Rotation;

public class RotatingUserAgentProvider(IUserAgentLoader<RotatingUserAgentProvider> loader, SiteOptions site, TimeProvider time)
	: Rotation<string>(time), IUserAgentProvider
{
	public virtual async ValueTask InitializeAsync(CancellationToken cancellationToken)
		=> Replace(await loader.LoadAsync(new RotationSource(site.Name, site.UserAgentFile), cancellationToken).ConfigureAwait(false));

	public virtual ValueTask<string> GetUserAgentAsync(Request request, CancellationToken cancellationToken) => ValueTask.FromResult(Next());
}
