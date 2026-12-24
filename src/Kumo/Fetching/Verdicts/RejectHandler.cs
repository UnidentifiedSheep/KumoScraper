using Kumo.Abstractions.Http;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;

namespace Kumo.Fetching.Verdicts;

internal sealed class RejectHandler(IKumoStore store, IRawStore raw, TypeRegistry types) : IVerdictHandler
{
	private readonly RejectedResponses _rejected = new(store, raw, types);

	public ResponseVerdictKind Kind => ResponseVerdictKind.Reject;

	public async Task HandleAsync(Attempt attempt, CancellationToken cancellationToken)
	{
		var kept = await _rejected.PrepareAsync(attempt, attempt.Reason, cancellationToken).ConfigureAwait(false);
		await store.RunAsync(
				attempt.RunId,
				async tx =>
				{
					await RejectedResponses.AppendAsync(tx, kept, cancellationToken).ConfigureAwait(false);
					await tx.RejectAsync(attempt.Request.Id, attempt.Reason, cancellationToken).ConfigureAwait(false);
				},
				cancellationToken)
			.ConfigureAwait(false);
	}
}
