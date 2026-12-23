using System.Collections.Frozen;
using Kumo.Running;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

namespace Kumo.Fetching;

/// <summary>Each site's HTTP client, configured when first asked for: sites are known only once the pipelines are defined.</summary>
internal sealed class SiteHttpClients(KumoPipelines pipelines) : IConfigureNamedOptions<HttpClientFactoryOptions>
{
	private readonly Lazy<FrozenDictionary<string, SiteOptions>> _sites = new(
		() => pipelines.All
			.SelectMany(p => p.Sites.Select(s => KeyValuePair.Create(SiteFetcherFactory.HttpClientName(p.Name, s), s)))
			.ToFrozenDictionary(StringComparer.Ordinal));

	public void Configure(HttpClientFactoryOptions options)
	{
	}

	public void Configure(string? name, HttpClientFactoryOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);
		if (name is null || !_sites.Value.TryGetValue(name, out var site))
			return;

		options.HttpClientActions.Add(client => client.Timeout = Timeout.InfiniteTimeSpan);
		options.HttpMessageHandlerBuilderActions.Add(handler => handler.PrimaryHandler = site.HttpHandler?.Invoke() ?? SiteHttpHandler.Create(site));
	}
}
