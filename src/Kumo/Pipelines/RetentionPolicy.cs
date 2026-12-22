using Kumo.Abstractions.Storage;

namespace Kumo.Pipelines;

/// <summary>A run is kept while it meets any rule that is set; with no rule every run is kept.</summary>
internal sealed record RetentionPolicy(int? KeepLastRuns, TimeSpan? KeepFor)
{
	public static RetentionPolicy KeepAll { get; } = new(null, null);

	public bool IsSet => KeepLastRuns is not null || KeepFor is not null;

	/// <param name="runs">Newest first.</param>
	public IEnumerable<RunInfo> ToDelete(IReadOnlyList<RunInfo> runs, DateTimeOffset now)
	{
		if (!IsSet)
			return [];

		// The latest run is what Resume and RunOnStart continue.
		return runs
			.Skip(1)
			.Select((run, index) => (Run: run, Position: index + 1))
			.Where(r => !r.Run.Pinned && r.Run.Status != RunStatus.Running)
			.Where(r => !(r.Position < KeepLastRuns) && !(now - (r.Run.FinishedAt ?? r.Run.StartedAt) <= KeepFor))
			.Select(r => r.Run);
	}
}
