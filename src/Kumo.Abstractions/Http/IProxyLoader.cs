namespace Kumo.Abstractions.Http;

/// <summary>Bound to a provider type, so each provider can get its list its own way.</summary>
public interface IProxyLoader<TProvider>
	where TProvider : IProxyProvider
{
	ValueTask<IReadOnlyList<Proxy>> LoadAsync(RotationSource source, CancellationToken cancellationToken);
}
