namespace Kumo.Abstractions.Storage;

/// <summary>Disposing without <see cref="CommitAsync"/> discards every change.</summary>
public interface IKumoTransaction : IAsyncDisposable
{
	/// <summary>Requests with a fingerprint already queued in this site and run are skipped.</summary>
	Task EnqueueAsync(string site, IEnumerable<NewRequest> requests, CancellationToken cancellationToken);

	Task AppendAsync(string stage, IEnumerable<NewJournalEntry> entries, CancellationToken cancellationToken);

	Task CompleteAsync(long requestId, CancellationToken cancellationToken);

	Task RetryAsync(long requestId, DateTimeOffset at, string reason, CancellationToken cancellationToken);

	/// <summary>Gives an unused lease back without counting the attempt; does nothing if the lease changed.</summary>
	Task ReleaseAsync(long requestId, DateTimeOffset leasedUntil, CancellationToken cancellationToken);

	/// <summary>Like a retry, but counted as a block, not an attempt.</summary>
	Task BlockAsync(long requestId, DateTimeOffset at, string reason, CancellationToken cancellationToken);

	/// <summary>After an error outside HTTP: back to the queue at <paramref name="at"/>, counted in Errors, not Attempts.</summary>
	Task RequeueAsync(long requestId, DateTimeOffset at, string reason, CancellationToken cancellationToken);

	Task RejectAsync(long requestId, string reason, CancellationToken cancellationToken);

	/// <summary>A finished request back to the queue as if new: attempts, blocks, errors and its last error cleared.</summary>
	Task RestartAsync(long requestId, DateTimeOffset at, CancellationToken cancellationToken);

	Task FailAsync(long requestId, string reason, CancellationToken cancellationToken);

	Task RecordFailureAsync(NewFailure failure, CancellationToken cancellationToken);

	/// <summary>Only if the run is still in <paramref name="expected"/>, so a status checked earlier cannot go stale; clears Incompatible.</summary>
	Task<bool> ChangeRunStatusAsync(RunStatus expected, RunStatus status, CancellationToken cancellationToken);

	/// <summary>Deletes the step's journal, offsets and failures, so it starts over.</summary>
	Task ResetStepAsync(string stepName, CancellationToken cancellationToken);

	Task CommitOffsetAsync(string consumer, int partition, long seq, CancellationToken cancellationToken);

	/// <summary>The pipeline as the run goes on with it; see <see cref="RunInfo.Definition"/>.</summary>
	Task SetDefinitionAsync(string definition, CancellationToken cancellationToken);

	Task CommitAsync(CancellationToken cancellationToken);
}
