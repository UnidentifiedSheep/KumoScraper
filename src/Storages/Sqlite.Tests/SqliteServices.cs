using Kumo.Abstractions.Serialization;
using Kumo.Storage.EntityFramework;
using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Storage.Sqlite.Tests;

internal static class SqliteServices
{
	/// <param name="path">A file, or <c>null</c> for an in-memory database.</param>
	public static async Task<ServiceProvider> CreateAsync(TypeRegistry types, TimeProvider? time = null, string? path = null)
	{
		var services = new ServiceCollection().AddSingleton(types);
		if (time is not null)
			services.AddSingleton(time);

		if (path is null)
			services.AddKumoSqliteInMemory();
		else
			services.AddKumoSqlite(path);

		var provider = services.BuildServiceProvider();
		await provider.MigrateKumoAsync(TestContext.Current.CancellationToken);
		return provider;
	}
}
