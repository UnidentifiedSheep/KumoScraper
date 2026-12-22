using Kumo.Abstractions.Storage;
using Kumo.Pipelines;

namespace Kumo.Running;

public interface IKumoRunner
{
	/// <summary>Starts a new run and returns when everything is fetched and processed.</summary>
	Task<RunInfo> RunAsync(string pipeline, CancellationToken cancellationToken = default);

	Task<RunInfo> RunAsync<TDefinition>(CancellationToken cancellationToken = default)
		where TDefinition : IPipelineDefinition;

	/// <summary>Continues a run that is not completed; leases of a dead process are waited out.</summary>
	Task<RunInfo> ResumeAsync(Guid runId, CancellationToken cancellationToken = default);

	Task<RunInfo> ResumeAsync(Guid runId, ResumeOptions options, CancellationToken cancellationToken = default);

	/// <summary>Continues the latest run of the pipeline.</summary>
	Task<RunInfo> ResumeAsync(string pipeline, CancellationToken cancellationToken = default);

	Task<RunInfo> ResumeAsync(string pipeline, ResumeOptions options, CancellationToken cancellationToken = default);

	Task<RunInfo> ResumeAsync<TDefinition>(CancellationToken cancellationToken = default)
		where TDefinition : IPipelineDefinition;

	Task<RunInfo> ResumeAsync<TDefinition>(ResumeOptions options, CancellationToken cancellationToken = default)
		where TDefinition : IPipelineDefinition;

	/// <summary>
	/// Processing of a completed run over its stored pages, no network: steps that are behind catch up;
	/// with <paramref name="from"/> that step and everything after it start over. Navigators and StartFrom do not run.
	/// </summary>
	Task<RunInfo> ReprocessAsync(Guid runId, string? from = null, CancellationToken cancellationToken = default);

	/// <summary>A pinned run is never deleted by the retention of its pipeline.</summary>
	Task PinAsync(Guid runId, CancellationToken cancellationToken = default);

	Task UnpinAsync(Guid runId, CancellationToken cancellationToken = default);

	/// <summary>Applies the pipeline's retention now; returns how many runs were deleted.</summary>
	Task<int> CleanupAsync(string pipeline, CancellationToken cancellationToken = default);

	Task<int> CleanupAsync<TDefinition>(CancellationToken cancellationToken = default)
		where TDefinition : IPipelineDefinition;

	Task<RunStats> GetStatsAsync(Guid runId, CancellationToken cancellationToken = default);
}
