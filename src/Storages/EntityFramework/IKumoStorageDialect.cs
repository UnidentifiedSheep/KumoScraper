namespace Kumo.Storage.EntityFramework;

/// <summary>What differs between databases.</summary>
public interface IKumoStorageDialect
{
	/// <summary>Held for every write and whole transaction; single-writer databases serialize here.</summary>
	ValueTask<IDisposable> AcquireWriteAsync(CancellationToken cancellationToken);

	/// <summary>Held for a read; a no-op where reads run beside the writer.</summary>
	ValueTask<IDisposable> AcquireReadAsync(CancellationToken cancellationToken);

	Task BeforeMigrateAsync(KumoDbContext context, CancellationToken cancellationToken);

	Task AfterDeleteAsync(KumoDbContext context, CancellationToken cancellationToken);
}
