using Kumo.Abstractions.Http;
using Kumo.Fetching;
using Kumo.Fetching.Verdicts;
using Kumo.Rotation;
using Microsoft.Extensions.DependencyInjection.Extensions;

// The usual home of AddXxx methods: found with no extra using.
namespace Microsoft.Extensions.DependencyInjection;

public static class KumoFetchingServices
{
	public static IServiceCollection AddKumoFetching(this IServiceCollection services)
	{
		ArgumentNullException.ThrowIfNull(services);

		services.TryAddSingleton(TimeProvider.System);
		services.TryAddEnumerable(
		[
			ServiceDescriptor.Singleton<IVerdictHandler, AcceptHandler>(),
			ServiceDescriptor.Singleton<IVerdictHandler, RejectHandler>(),
			ServiceDescriptor.Singleton<IVerdictHandler, FailHandler>(),
			ServiceDescriptor.Singleton<IVerdictHandler, RetryHandler>(),
			ServiceDescriptor.Singleton<IVerdictHandler, BlockHandler>(),
		]);
		services.TryAddSingleton<VerdictDispatcher>();
		services.TryAddSingleton<HostThrottles>();
		services.TryAddSingleton<ProxyGates>();
		services.TryAddSingleton(new DomainRateLimiterOptions());
		services.TryAddSingleton(typeof(IProxyLoader<>), typeof(JsonProxyLoader<>));
		services.TryAddSingleton(typeof(IUserAgentLoader<>), typeof(JsonUserAgentLoader<>));
		return services;
	}
}
