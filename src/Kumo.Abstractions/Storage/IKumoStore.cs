namespace Kumo.Abstractions.Storage;

public interface IKumoStore
{
	Task<RunInfo> CreateRunAsync(string pipeline, CancellationToken cancellationToken) => CreateRunAsync(pipeline, null, cancellationToken);

	/// <param name="definition">See <see cref="RunInfo.Definition"/>.</param>
	Task<RunInfo> CreateRunAsync(string pipeline, string? definition, CancellationToken cancellationToken);

	Task<RunInfo?> GetRunAsync(Guid runId, CancellationToken cancellationToken);

	/// <summary>The latest run still <c>Running</c>, e.g. one a dead process left; not a failed or cancelled one (that is <c>RunOrResumeAsync</c>).</summary>
	Task<RunInfo?> FindUnfinishedRunAsync(string pipeline, CancellationToken cancellationToken);

	/// <summary>Newest first.</summary>
	Task<IReadOnlyList<RunInfo>> ListRunsAsync(string pipeline, CancellationToken cancellationToken);

	Task SetRunStatusAsync(Guid runId, RunStatus status, CancellationToken cancellationToken);

	Task SetPinnedAsync(Guid runId, bool pinned, CancellationToken cancellationToken);

	/// <summary>The run cannot go on with the current types; cleared when it is resumed.</summary>
	Task MarkIncompatibleAsync(Guid runId, CancellationToken cancellationToken);

	Task DeleteRunAsync(Guid runId, CancellationToken cancellationToken);

	/// <summary>By priority, then FIFO; leases that expire come back to the queue.</summary>
	Task<IReadOnlyList<QueuedRequest>> LeaseAsync(
		Guid runId,
		string site,
		int max,
		TimeSpan leaseFor,
		CancellationToken cancellationToken);

	Task<QueueCounts> CountAsync(Guid runId, string site, CancellationToken cancellationToken);

	/// <summary>By the registry name of the page type; <see cref="QueueCounts.Waiting"/> is not split.</summary>
	Task<IReadOnlyDictionary<string, QueueCounts>> CountByPageTypeAsync(Guid runId, string site, CancellationToken cancellationToken);

	/// <summary>The most frequent last errors of rejected, failed and waiting requests, most first.</summary>
	Task<IReadOnlyList<ReasonCount>> CountReasonsAsync(Guid runId, string site, int limit, CancellationToken cancellationToken);

	/// <summary>Oldest first.</summary>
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

	/// <summary>Oldest first.</summary>
	Task<IReadOnlyList<FailureRecord>> ListFailuresAsync(Guid runId, int limit, CancellationToken cancellationToken);

	Task<IReadOnlyList<FailureCount>> CountFailuresAsync(Guid runId, CancellationToken cancellationToken);

	/// <summary>By partition; empty when the consumer has none yet.</summary>
	Task<IReadOnlyDictionary<int, long>> GetOffsetsAsync(Guid runId, string consumer, CancellationToken cancellationToken);

	/// <summary><c>null</c> when the retention of the pipeline never ran.</summary>
	Task<DateTimeOffset?> GetRetentionCheckAsync(string pipeline, CancellationToken cancellationToken);

	Task SetRetentionCheckAsync(string pipeline, DateTimeOffset checkedAt, CancellationToken cancellationToken);

	Task<IKumoTransaction> BeginAsync(Guid runId, CancellationToken cancellationToken);
}
