namespace Kumo.Abstractions.Http;

/// <summary>Bound to a provider type, so each provider can get its list its own way.</summary>
public interface IUserAgentLoader<TProvider>
	where TProvider : IUserAgentProvider
{
	ValueTask<IReadOnlyList<string>> LoadAsync(RotationSource source, CancellationToken cancellationToken);
}
