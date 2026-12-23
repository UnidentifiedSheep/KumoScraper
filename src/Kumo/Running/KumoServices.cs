using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Serialization;
using Kumo.Failures;
using Kumo.Fetching;
using Kumo.Pipelines;
using Kumo.Running;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

// The usual home of AddXxx methods: found with no extra using.
namespace Microsoft.Extensions.DependencyInjection;

public static class KumoServices
{
	/// <summary>Pipelines, the runner and everything they share; the pipelines are defined from the provider on first use. Storage is registered separately.</summary>
	public static IServiceCollection AddKumo(this IServiceCollection services, Action<KumoBuilder> configure)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(configure);

		if (services.Any(s => s.ServiceType == typeof(KumoPipelines)))
			throw new InvalidOperationException("AddKumo is called twice; declare all pipelines in one call.");

		var builder = new KumoBuilder();
		configure(builder);

		services.AddSingleton(s => builder.Build(s));
		services.AddSingleton(s => s.GetRequiredService<KumoSetup>().Starts);
		services.AddSingleton(s =>
		{
			var setup = s.GetRequiredService<KumoSetup>();
			return new KumoPipelines(setup.Pipelines, setup.Definitions);
		});
		services.TryAddSingleton(s =>
		{
			var setup = s.GetRequiredService<KumoSetup>();
			return KumoTypes.Create(setup.Pipelines, setup.Types);
		});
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

		if (builder.RunsOnStart)
			services.AddHostedService<KumoHostedService>();

		// Retention is set inside the definitions; without any the service ends at once.
		services.AddHostedService<KumoRetentionService>();

		services.AddHttpClient();
		services.AddSingleton<IConfigureOptions<HttpClientFactoryOptions>, SiteHttpClients>();
		return services;
	}
}
