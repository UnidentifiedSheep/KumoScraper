using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;

namespace Kumo.Fetching.Verdicts;

/// <summary>Like a retry, but counted as a block instead of an attempt.</summary>
internal sealed class BlockHandler(IKumoStore store, IRetryStrategy strategy, TimeProvider time) : IVerdictHandler
{
	public ResponseVerdictKind Kind => ResponseVerdictKind.Blocked;

	public Task HandleAsync(Attempt attempt, CancellationToken cancellationToken)
	{
		var request = attempt.Request;
		var at = strategy.NextAttempt(request, attempt.Verdict, time.GetUtcNow());

		return store.RunAsync(
			attempt.RunId,
			tx => at is { } next
				? tx.BlockAsync(request.Id, next, attempt.Reason, cancellationToken)
				: tx.FailAsync(request.Id, $"{attempt.Reason} (blocked {request.Blocks + 1} times)", cancellationToken),
			cancellationToken);
	}
}
