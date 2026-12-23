using Kumo.Abstractions.Storage;
using Kumo.Storage.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

// The usual home of AddXxx methods: found with no extra using.
namespace Microsoft.Extensions.DependencyInjection;

public static class KumoStorageServices
{
	/// <summary>For provider packages; needs a <c>TypeRegistry</c> in the container.</summary>
	public static IServiceCollection AddKumoEntityFrameworkStores(this IServiceCollection services)
	{
		ArgumentNullException.ThrowIfNull(services);

		services.TryAddSingleton(TimeProvider.System);
		services.TryAddSingleton<IKumoStore, EfKumoStore>();
		services.TryAddSingleton<IRawStore, EfRawStore>();
		return services;
	}

	/// <summary>Run once at startup.</summary>
	public static async Task MigrateKumoAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(services);

		var contexts = services.GetRequiredService<IDbContextFactory<KumoDbContext>>();
		var dialect = services.GetRequiredService<IKumoStorageDialect>();

		using (await dialect.AcquireWriteAsync(cancellationToken).ConfigureAwait(false))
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
