namespace Kumo.Storage.EntityFramework;

/// <summary>What differs between databases.</summary>
public interface IKumoStorageDialect
{
	/// <summary>Held for every operation and whole transaction; single-writer databases serialize here.</summary>
	ValueTask<IDisposable> AcquireAsync(CancellationToken cancellationToken);

	Task BeforeMigrateAsync(KumoDbContext context, CancellationToken cancellationToken);

	Task AfterDeleteAsync(KumoDbContext context, CancellationToken cancellationToken);
}
