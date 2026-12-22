using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;

namespace Kumo.Fetching.Verdicts;

internal sealed class RejectHandler(IKumoStore store) : IVerdictHandler
{
	public ResponseVerdictKind Kind => ResponseVerdictKind.Reject;

	public Task HandleAsync(Attempt attempt, CancellationToken cancellationToken)
		=> store.RunAsync(attempt.RunId, tx => tx.RejectAsync(attempt.Request.Id, attempt.Reason, cancellationToken), cancellationToken);
}
