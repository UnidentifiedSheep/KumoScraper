using Kumo.Storage.EntityFramework;
using Kumo.Storage.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;

// The usual home of AddXxx methods: found with no extra using.
namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Run <c>MigrateKumoAsync</c> at startup.</summary>
public static class KumoSqliteServices
{
	public const string DefaultConnectionStringName = "Kumo";

	/// <summary>From <c>ConnectionStrings</c>; <c>Data Source=:memory:</c> keeps it in memory.</summary>
	public static IServiceCollection AddKumoSqlite(
		this IServiceCollection services,
		IConfiguration configuration,
		string name = DefaultConnectionStringName)
	{
		ArgumentNullException.ThrowIfNull(configuration);

		var connectionString = configuration.GetConnectionString(name);
		if (string.IsNullOrWhiteSpace(connectionString))
			throw new InvalidOperationException($"Connection string '{name}' is not configured (ConnectionStrings:{name}).");

		return services.AddKumoSqliteConnectionString(connectionString);
	}

	public static IServiceCollection AddKumoSqlite(this IServiceCollection services, string path)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(path);
		return services.AddKumoSqliteConnectionString(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
	}

	public static IServiceCollection AddKumoSqliteInMemory(this IServiceCollection services)
		=> services.AddKumoSqliteConnectionString("Data Source=:memory:");

	public static IServiceCollection AddKumoSqliteConnectionString(this IServiceCollection services, string connectionString)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

		_ = new SqliteConnectionStringBuilder(connectionString);

		services.AddSingleton(_ => SqliteDatabaseOptions.FromConnectionString(connectionString));
		services.AddSingleton<IKumoStorageDialect, SqliteStorageDialect>();
		services.AddPooledDbContextFactory<KumoDbContext>((provider, options) =>
		{
			var sqlite = provider.GetRequiredService<SqliteDatabaseOptions>();
			if (sqlite.Connection is not null)
				options.UseSqlite(sqlite.Connection, Configure);
			else
				options.UseSqlite(sqlite.ConnectionString, Configure);
		});

		return services.AddKumoEntityFrameworkStores();
	}

	internal static void Configure(SqliteDbContextOptionsBuilder sqlite)
		=> sqlite.MigrationsAssembly(typeof(KumoSqliteServices).Assembly.GetName().Name);
}
