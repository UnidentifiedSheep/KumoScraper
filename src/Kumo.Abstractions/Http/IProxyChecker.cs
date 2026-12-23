namespace Kumo.Abstractions.Http;

/// <summary>Whether a proxy works: asked before it joins the rotation and after it gave no response; a throw or a timeout counts as dead.</summary>
public interface IProxyChecker
{
	ValueTask<bool> IsAliveAsync(Proxy proxy, CancellationToken cancellationToken);
}
