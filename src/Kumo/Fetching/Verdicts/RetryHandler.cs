using Kumo.Abstractions.Http;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;

namespace Kumo.Fetching.Verdicts;

internal sealed class RetryHandler(IKumoStore store, TimeProvider time, IRawStore raw, TypeRegistry types) : IVerdictHandler
{
	private readonly RejectedResponses _rejected = new(store, raw, types);

	public ResponseVerdictKind Kind => ResponseVerdictKind.Retry;

	public async Task HandleAsync(Attempt attempt, CancellationToken cancellationToken)
	{
		var request = attempt.Request;
		if (attempt.Retries.NextAttempt(request, attempt.Verdict, time.GetUtcNow()) is { } next)
		{
			await store.RunAsync(attempt.RunId, tx => tx.RetryAsync(request.Id, next, attempt.Reason, cancellationToken), cancellationToken)
				.ConfigureAwait(false);
			return;
		}

		// Given up: the last answer is kept like a rejected one.
		var reason = $"{attempt.Reason} (gave up after {request.Attempts} attempts)";
		var kept = await _rejected.PrepareAsync(attempt, reason, cancellationToken).ConfigureAwait(false);
		await store.RunAsync(
				attempt.RunId,
				async tx =>
				{
					await RejectedResponses.AppendAsync(tx, kept, cancellationToken).ConfigureAwait(false);
					await tx.FailAsync(request.Id, reason, cancellationToken).ConfigureAwait(false);
				},
				cancellationToken)
			.ConfigureAwait(false);
	}
}
