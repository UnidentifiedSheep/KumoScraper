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
/// <param name="Read">Entries the step has read from its source.</param>
public sealed record StepStats(string Name, StageRole Role, long? Output, long Read, int Skipped)
{
	/// <summary>A processor's output or what a sink wrote; null for other steps.</summary>
	public string? Line => Role switch
	{
		StageRole.Processor => $"{Name} {Output}",
		StageRole.Sink => $"{Name} {Read - Skipped} written",
		_ => null,
	};
}
