using System.Collections.Frozen;
using Kumo.Running;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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
		options.HttpMessageHandlerBuilderActions.Add(builder =>
		{
			builder.PrimaryHandler = site.HttpHandler?.Invoke() ?? SiteHttpHandler.Create(site);
			foreach (var create in site.HttpHandlers)
				builder.AdditionalHandlers.Add(create(builder.Services));

			// Last, so it sees what the handlers above made of the request.
			var logging = builder.Services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance;
			builder.AdditionalHandlers.Add(new HttpTraceHandler(logging.CreateLogger<HttpFetcher>()));
		});
	}
}
