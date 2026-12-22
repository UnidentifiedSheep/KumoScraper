namespace Kumo.Abstractions.Storage;

/// <summary>Runs, site queues, stage journals and consumer offsets.</summary>
public interface IKumoStore
{
	Task<RunInfo> CreateRunAsync(string pipeline, CancellationToken cancellationToken);

	Task<RunInfo?> GetRunAsync(Guid runId, CancellationToken cancellationToken);

	/// <summary>The latest run of the pipeline that is still <see cref="RunStatus.Running"/>.</summary>
	Task<RunInfo?> FindUnfinishedRunAsync(string pipeline, CancellationToken cancellationToken);

	/// <summary>Newest first.</summary>
	Task<IReadOnlyList<RunInfo>> ListRunsAsync(string pipeline, CancellationToken cancellationToken);

	Task SetRunStatusAsync(Guid runId, RunStatus status, CancellationToken cancellationToken);

	Task SetPinnedAsync(Guid runId, bool pinned, CancellationToken cancellationToken);

	Task DeleteRunAsync(Guid runId, CancellationToken cancellationToken);

	/// <summary>
	/// Takes due requests by priority, then FIFO. Leased requests return to the queue
	/// when the lease expires, so a crashed worker loses nothing.
	/// </summary>
	Task<IReadOnlyList<QueuedRequest>> LeaseAsync(
		Guid runId,
		string site,
		int max,
		TimeSpan leaseFor,
		CancellationToken cancellationToken);

	Task<QueueCounts> CountAsync(Guid runId, string site, CancellationToken cancellationToken);

	/// <summary>Requests in a status, oldest first; e.g. failed ones with their reasons.</summary>
	Task<IReadOnlyList<QueuedRequest>> ListRequestsAsync(
		Guid runId,
		string site,
		RequestStatus status,
		int limit,
		CancellationToken cancellationToken);

	Task<IReadOnlyList<JournalEntry>> ReadAsync(
		Guid runId,
		string stage,
		long afterSeq,
		int limit,
		Partition partition,
		CancellationToken cancellationToken);

	/// <summary>0 when the journal is empty.</summary>
	Task<long> LastSeqAsync(Guid runId, string stage, CancellationToken cancellationToken);

	/// <summary>0 when nothing was committed yet.</summary>
	Task<long> GetOffsetAsync(Guid runId, string consumer, int partition, CancellationToken cancellationToken);

	Task<IKumoTransaction> BeginAsync(Guid runId, CancellationToken cancellationToken);
}
