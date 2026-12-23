using Kumo.Storage.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Storage.Sqlite;

/// <summary>For <c>dotnet ef migrations</c> only.</summary>
internal sealed class DesignTimeContextFactory : IDesignTimeDbContextFactory<KumoDbContext>
{
	public KumoDbContext CreateDbContext(string[] args)
		=> new(new DbContextOptionsBuilder<KumoDbContext>()
			.UseSqlite("Data Source=design.db", KumoSqliteServices.Configure)
			.Options);
}
