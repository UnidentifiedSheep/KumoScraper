using Kumo.Abstractions.Http;

namespace Kumo.Rotation;

/// <summary>A JSON array of strings: <c>["Mozilla/5.0 ...", "Mozilla/5.0 ..."]</c>.</summary>
public sealed class JsonUserAgentLoader<TProvider> : IUserAgentLoader<TProvider>
	where TProvider : IUserAgentProvider
{
	public async ValueTask<IReadOnlyList<string>> LoadAsync(RotationSource source, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(source);

		var file = source.File
			?? throw new InvalidOperationException($"Site '{source.Site}' has no user agent file; set it with SetUserAgents(file).");
		var agents = await JsonFile.ReadAsync<string>(file, "user agents", cancellationToken).ConfigureAwait(false);
		if (agents.FindIndex(string.IsNullOrWhiteSpace) is var blank and >= 0)
			throw new InvalidDataException($"User agent {blank} in '{file}' is empty.");

		return agents;
	}
}
