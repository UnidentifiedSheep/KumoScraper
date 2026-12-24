using Kumo.Abstractions.Storage;
using Kumo.Pipelines;

namespace Kumo.Running;

/// <summary>A cancelled run throws <see cref="OperationCanceledException"/>; its status stays <c>Cancelled</c> in the store.</summary>
public interface IKumoRunner
{
	/// <summary>Starts a new run and returns when everything is fetched and processed.</summary>
	Task<RunInfo> RunAsync(string pipeline, CancellationToken cancellationToken = default);

	Task<RunInfo> RunAsync<TDefinition>(CancellationToken cancellationToken = default)
		where TDefinition : IPipelineDefinition;

	/// <summary>With limits for this launch, or from requests of your choosing instead of the sites' start.</summary>
	Task<RunInfo> RunAsync(string pipeline, RunOptions options, CancellationToken cancellationToken = default);

	Task<RunInfo> RunAsync<TDefinition>(RunOptions options, CancellationToken cancellationToken = default)
		where TDefinition : IPipelineDefinition;

	/// <summary>Continues a run that is not completed; leases of a dead process are waited out unless released.</summary>
	/// <exception cref="IncompatibleRunException">A step reads another journal or type than the run stored, or its records no longer read.</exception>
	Task<RunInfo> ResumeAsync(Guid runId, ResumeOptions? options = null, CancellationToken cancellationToken = default);

	/// <summary>Continues the latest run of the pipeline.</summary>
	Task<RunInfo> ResumeAsync(string pipeline, ResumeOptions? options = null, CancellationToken cancellationToken = default);

	Task<RunInfo> ResumeAsync<TDefinition>(ResumeOptions? options = null, CancellationToken cancellationToken = default)
		where TDefinition : IPipelineDefinition;

	/// <summary>The latest run unless it is completed or cannot go on with the pipeline as it is now; else a new run. What <c>RunOnStart</c> does.</summary>
	Task<RunInfo> RunOrResumeAsync(string pipeline, ResumeOptions? options = null, CancellationToken cancellationToken = default);

	Task<RunInfo> RunOrResumeAsync<TDefinition>(ResumeOptions? options = null, CancellationToken cancellationToken = default)
		where TDefinition : IPipelineDefinition;

	/// <summary>Completed run over its stored pages, no network; <paramref name="from"/> starts that step and what follows over.</summary>
	/// <exception cref="IncompatibleRunException">As for a resume.</exception>
	Task<RunInfo> ReprocessAsync(Guid runId, string? from = null, CancellationToken cancellationToken = default);

	/// <summary>A pinned run is never deleted by the retention of its pipeline.</summary>
	Task PinAsync(Guid runId, CancellationToken cancellationToken = default);

	Task UnpinAsync(Guid runId, CancellationToken cancellationToken = default);

	/// <summary>Deletes the runs the pipeline's retention no longer keeps; returns how many.</summary>
	Task<int> CleanupAsync(string pipeline, CancellationToken cancellationToken = default);

	Task<int> CleanupAsync<TDefinition>(CancellationToken cancellationToken = default)
		where TDefinition : IPipelineDefinition;

	Task<RunStats> GetStatsAsync(Guid runId, CancellationToken cancellationToken = default);

	/// <summary>Oldest first, with their <c>LastError</c>; <paramref name="site"/> null: of every site.</summary>
	Task<IReadOnlyList<QueuedRequest>> ListRequestsAsync(
		Guid runId,
		RequestStatus status,
		string? site = null,
		int limit = 1000,
		CancellationToken cancellationToken = default);

	/// <summary>Finished requests back to the queue as if new, then <c>ResumeAsync</c> fetches them; not for a completed run, whose sinks are done (take them into a new run with <see cref="RunOptions.StartWith(IEnumerable{QueuedRequest})"/>).</summary>
	/// <returns>How many.</returns>
	Task<int> RequeueAsync(Guid runId, RequestStatus status, Func<QueuedRequest, bool>? which = null, CancellationToken cancellationToken = default);

	/// <summary>Answers the site turned away, with body and headers, oldest first; only those it kept (<c>SiteOptions.KeepRejected</c>).</summary>
	Task<IReadOnlyList<RejectedResponse>> ListRejectedResponsesAsync(Guid runId, string site, int limit = 100, CancellationToken cancellationToken = default);
}
