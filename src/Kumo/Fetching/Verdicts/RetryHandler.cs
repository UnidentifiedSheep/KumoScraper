using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;

namespace Kumo.Fetching.Verdicts;

/// <summary>Back to the queue when the strategy says so, otherwise failed.</summary>
internal sealed class RetryHandler(IKumoStore store, IRetryStrategy strategy, TimeProvider time) : IVerdictHandler
{
	public ResponseVerdictKind Kind => ResponseVerdictKind.Retry;

	public Task HandleAsync(Attempt attempt, CancellationToken cancellationToken)
	{
		var request = attempt.Request;
		var at = strategy.NextAttempt(request, attempt.Verdict, time.GetUtcNow());

		return store.RunAsync(
			attempt.RunId,
			tx => at is { } next
				? tx.RetryAsync(request.Id, next, attempt.Reason, cancellationToken)
				: tx.FailAsync(request.Id, $"{attempt.Reason} (gave up after {request.Attempts} attempts)", cancellationToken),
			cancellationToken);
	}
}
