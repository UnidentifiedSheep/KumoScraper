namespace Kumo.Abstractions.Storage;

/// <summary>All or nothing: disposing without <see cref="CommitAsync"/> discards every change.</summary>
public interface IKumoTransaction : IAsyncDisposable
{
	/// <summary>Requests already queued in this site and run (same fingerprint) are skipped.</summary>
	Task EnqueueAsync(string site, IEnumerable<NewRequest> requests, CancellationToken cancellationToken);

	Task AppendAsync(string stage, IEnumerable<NewJournalEntry> entries, CancellationToken cancellationToken);

	Task CompleteAsync(long requestId, CancellationToken cancellationToken);

	Task RetryAsync(long requestId, DateTimeOffset at, string reason, CancellationToken cancellationToken);

	Task RejectAsync(long requestId, string reason, CancellationToken cancellationToken);

	Task FailAsync(long requestId, string reason, CancellationToken cancellationToken);

	Task CommitOffsetAsync(string consumer, int partition, long seq, CancellationToken cancellationToken);

	Task CommitAsync(CancellationToken cancellationToken);
}
