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
	int Failures)
{
	/// <summary>By site, then by page type (its class name; the registry name where two share one).</summary>
	public IReadOnlyDictionary<string, IReadOnlyDictionary<string, QueueCounts>> ByPageType { get; init; }
		= new Dictionary<string, IReadOnlyDictionary<string, QueueCounts>>();

	/// <summary>The most frequent reasons of rejected, failed and waiting requests, most first; told without the proxy or the attempts.</summary>
	public IReadOnlyList<SiteReason> Reasons { get; init; } = [];
}

/// <param name="Status">Rejected or Failed; Pending for requests waiting for a retry.</param>
public sealed record SiteReason(string Site, RequestStatus Status, string Reason, int Count);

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
