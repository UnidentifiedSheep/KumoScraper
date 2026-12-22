using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;

namespace Kumo.Fetching.Verdicts;

internal sealed class FailHandler(IKumoStore store) : IVerdictHandler
{
	public ResponseVerdictKind Kind => ResponseVerdictKind.Fail;

	public Task HandleAsync(Attempt attempt, CancellationToken cancellationToken)
		=> store.RunAsync(attempt.RunId, tx => tx.FailAsync(attempt.Request.Id, attempt.Reason, cancellationToken), cancellationToken);
}
