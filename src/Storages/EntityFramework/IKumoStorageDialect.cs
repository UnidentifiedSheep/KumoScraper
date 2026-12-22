namespace Kumo.Storage.EntityFramework;

/// <summary>What differs between databases; everything else is shared EF code.</summary>
public interface IKumoStorageDialect
{
	/// <summary>Held for every operation and for a whole transaction; databases with a single writer serialize here.</summary>
	ValueTask<IDisposable> AcquireAsync(CancellationToken cancellationToken);

	/// <summary>Runs before migrations, e.g. settings that only apply to an empty database.</summary>
	Task BeforeMigrateAsync(KumoDbContext context, CancellationToken cancellationToken);

	/// <summary>Runs after rows were deleted, e.g. to give the space back.</summary>
	Task AfterDeleteAsync(KumoDbContext context, CancellationToken cancellationToken);
}
