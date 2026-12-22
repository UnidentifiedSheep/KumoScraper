using Kumo.Fetching.Verdicts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kumo.Fetching;

public static class KumoFetchingServices
{
	/// <summary>What every site's fetching shares: the verdict handlers and their dispatcher.</summary>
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
		return services;
	}
}
