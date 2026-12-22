using Kumo.Abstractions.Http;

namespace Kumo.Fetching.Verdicts;

/// <summary>What happens to a request after one kind of verdict. Each handler owns its transaction.</summary>
internal interface IVerdictHandler
{
	ResponseVerdictKind Kind { get; }

	Task HandleAsync(Attempt attempt, CancellationToken cancellationToken);
}
