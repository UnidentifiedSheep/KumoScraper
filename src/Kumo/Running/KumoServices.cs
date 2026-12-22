using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Serialization;
using Kumo.Failures;
using Kumo.Fetching;
using Kumo.Pipelines;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kumo.Running;

public static class KumoServices
{
	/// <summary>Pipelines, the runner and everything they share. A storage provider is registered separately.</summary>
	public static IServiceCollection AddKumo(this IServiceCollection services, Action<KumoBuilder> configure)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(configure);

		if (services.Any(s => s.ServiceType == typeof(KumoPipelines)))
			throw new InvalidOperationException("AddKumo is called twice; declare all pipelines in one call.");

		var builder = new KumoBuilder();
		configure(builder);
		var setup = builder.Build();
		var pipelines = setup.Pipelines;

		services.AddSingleton(new KumoPipelines(pipelines, setup.Definitions));
		services.TryAddSingleton(_ => KumoTypes.Create(pipelines, setup.Types));
		services.TryAddSingleton(new KumoOptions());
		services.TryAddSingleton(new DomainRateLimiterOptions());
		services.TryAddSingleton<RunServices>();
		services.TryAddSingleton<RunClaims>();
		services.TryAddSingleton<RunStatistics>();
		services.TryAddSingleton<RunRetention>();
		services.TryAddSingleton<IKumoRunner, KumoRunner>();
		services.TryAddSingleton(new DefaultKumoExceptionHandlerOptions());
		services.TryAddSingleton<DefaultKumoExceptionHandler>();
		services.TryAddSingleton<IKumoExceptionHandler>(s => s.GetRequiredService<DefaultKumoExceptionHandler>());
		services.AddKumoFetching();

		if (setup.Starts.All.Count > 0)
		{
			services.AddSingleton(setup.Starts);
			services.AddHostedService<KumoHostedService>();
		}

		if (pipelines.Any(p => p.Retention.IsSet))
			services.AddHostedService<KumoRetentionService>();

		foreach (var pipeline in pipelines)
		{
			foreach (var site in pipeline.Sites)
			{
				services.TryAddSingleton(site.Limiter);
				services
					.AddHttpClient(SiteFetcherFactory.HttpClientName(pipeline.Name, site), client => client.Timeout = Timeout.InfiniteTimeSpan)
					.ConfigurePrimaryHttpMessageHandler(() => site.HttpHandler?.Invoke() ?? SiteHttpHandler.Create(site));
			}
		}

		return services;
	}
}
