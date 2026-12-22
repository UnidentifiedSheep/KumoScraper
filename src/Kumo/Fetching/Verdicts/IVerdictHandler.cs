using Kumo.Abstractions.Http;

namespace Kumo.Fetching.Verdicts;

/// <summary>Each handler owns its transaction.</summary>
internal interface IVerdictHandler
{
	ResponseVerdictKind Kind { get; }

	Task HandleAsync(Attempt attempt, CancellationToken cancellationToken);
}
