using Kumo.Storage.EntityFramework;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Storage.Sqlite;

/// <summary>Run <c>MigrateKumoAsync</c> at startup after any of these.</summary>
public static class KumoSqliteServices
{
	public const string DefaultConnectionStringName = "Kumo";

	/// <summary>
	/// Connection string <paramref name="name"/> from <c>ConnectionStrings</c>, e.g. <c>Data Source=kumo.db</c>;
	/// <c>Data Source=:memory:</c> keeps the database in memory.
	/// </summary>
	/// <exception cref="InvalidOperationException">The connection string is missing.</exception>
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

	/// <summary>Kumo storage in a SQLite file.</summary>
	public static IServiceCollection AddKumoSqlite(this IServiceCollection services, string path)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(path);
		return services.AddKumoSqliteConnectionString(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
	}

	/// <summary>Kumo storage in memory, living as long as the container; for tests and one-off runs.</summary>
	public static IServiceCollection AddKumoSqliteInMemory(this IServiceCollection services)
		=> services.AddKumoSqliteConnectionString("Data Source=:memory:");

	public static IServiceCollection AddKumoSqliteConnectionString(this IServiceCollection services, string connectionString)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

		// Parse now, so a malformed connection string fails at registration, not at first use.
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
