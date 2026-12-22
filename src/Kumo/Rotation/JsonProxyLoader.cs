using Kumo.Abstractions.Http;

namespace Kumo.Rotation;

/// <summary>A JSON array of objects: <c>[{ "address": "http://1.2.3.4:8080", "user": "u", "password": "p" }]</c>.</summary>
public sealed class JsonProxyLoader<TProvider> : IProxyLoader<TProvider>
	where TProvider : IProxyProvider
{
	private static readonly string[] Schemes = ["http", "https", "socks4", "socks4a", "socks5"];

	public async ValueTask<IReadOnlyList<Proxy>> LoadAsync(RotationSource source, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(source);

		var file = source.File
			?? throw new InvalidOperationException($"Site '{source.Site}' has no proxy file; set it with SetProxies(file).");
		var entries = await JsonFile.ReadAsync<Entry>(file, "proxies", cancellationToken).ConfigureAwait(false);
		return [.. entries.Select((entry, index) => Parse(entry, index, file))];
	}

	private static Proxy Parse(Entry entry, int index, string file)
	{
		if (!Uri.TryCreate(entry.Address, UriKind.Absolute, out var address) || !Schemes.Contains(address.Scheme))
			throw new InvalidDataException(
				$"Proxy {index} in '{file}' has address '{entry.Address}'; it must be absolute with one of: {string.Join(", ", Schemes)}.");

		return new Proxy(address, entry.User, entry.Password);
	}

	private sealed record Entry(string? Address, string? User, string? Password);
}
