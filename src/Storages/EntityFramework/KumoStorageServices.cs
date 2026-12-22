using Kumo.Abstractions.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kumo.Storage.EntityFramework;

public static class KumoStorageServices
{
	/// <summary>
	/// Stores on top of a registered <see cref="IDbContextFactory{KumoDbContext}"/> and <see cref="IKumoStorageDialect"/>;
	/// called by the provider packages. Needs a <c>TypeRegistry</c> in the container.
	/// </summary>
	public static IServiceCollection AddKumoEntityFrameworkStores(this IServiceCollection services)
	{
		ArgumentNullException.ThrowIfNull(services);

		services.TryAddSingleton(TimeProvider.System);
		services.TryAddSingleton<IKumoStore, EfKumoStore>();
		services.TryAddSingleton<IRawStore, EfRawStore>();
		return services;
	}

	/// <summary>Creates or updates the schema; run once at startup.</summary>
	public static async Task MigrateKumoAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(services);

		var contexts = services.GetRequiredService<IDbContextFactory<KumoDbContext>>();
		var dialect = services.GetRequiredService<IKumoStorageDialect>();

		using (await dialect.AcquireAsync(cancellationToken).ConfigureAwait(false))
		{
			var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
			await using (context.ConfigureAwait(false))
			{
				await dialect.BeforeMigrateAsync(context, cancellationToken).ConfigureAwait(false);
				await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
			}
		}
	}
}
