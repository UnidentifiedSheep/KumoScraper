using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Storage;

namespace Kumo.Running;

public sealed record RunStats(
	Guid RunId,
	string Pipeline,
	RunStatus Status,
	TimeSpan Duration,
	IReadOnlyDictionary<string, QueueCounts> Sites,
	IReadOnlyList<StepStats> Steps,
	int Failures);

/// <param name="Output">Items in the step's journal; only processors have one.</param>
/// <param name="Skipped">Entries the step skipped.</param>
public sealed record StepStats(string Name, StageRole Role, long? Output, int Skipped);
