using Kumo.Abstractions.Storage;
using Kumo.Pipelines;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kumo.Running;

/// <summary>Entry points; a run itself is a <see cref="RunExecution"/>.</summary>
internal sealed partial class KumoRunner(
	KumoPipelines pipelines,
	RunServices services,
	RunClaims claims,
	RunStatistics statistics,
	RunRetention retention,
	ILogger<KumoRunner>? logger = null) : IKumoRunner
{
	private readonly ILogger _logger = logger ?? NullLogger<KumoRunner>.Instance;

	private IKumoStore Store => services.Store;

	public async Task<RunInfo> RunAsync(string pipeline, CancellationToken cancellationToken = default)
	{
		var plan = pipelines.Get(pipeline);
		var run = await Store.CreateRunAsync(plan.Name, cancellationToken).ConfigureAwait(false);
		claims.Claim(run.Id);
		return await ExecuteAsync(plan, run, RunMode.Online, cancellationToken).ConfigureAwait(false);
	}

	public Task<RunInfo> RunAsync<TDefinition>(CancellationToken cancellationToken = default)
		where TDefinition : IPipelineDefinition
		=> RunAsync(pipelines.NameOf<TDefinition>(), cancellationToken);

	public async Task<RunInfo> ResumeAsync(Guid runId, ResumeOptions? options = null, CancellationToken cancellationToken = default)
	{
		var run = await Store.GetRunAsync(runId, cancellationToken).ConfigureAwait(false)
			?? throw new ArgumentException($"No run {runId}.", nameof(runId));
		return await ResumeAsync(run, options ?? new ResumeOptions(), cancellationToken).ConfigureAwait(false);
	}

	public async Task<RunInfo> ResumeAsync(string pipeline, ResumeOptions? options = null, CancellationToken cancellationToken = default)
	{
		var runs = await Store.ListRunsAsync(pipelines.Get(pipeline).Name, cancellationToken).ConfigureAwait(false);
		var run = runs.Count > 0 ? runs[0] : throw new InvalidOperationException($"Pipeline '{pipeline}' has no runs to resume.");
		return await ResumeAsync(run, options ?? new ResumeOptions(), cancellationToken).ConfigureAwait(false);
	}

	public Task<RunInfo> ResumeAsync<TDefinition>(ResumeOptions? options = null, CancellationToken cancellationToken = default)
		where TDefinition : IPipelineDefinition
		=> ResumeAsync(pipelines.NameOf<TDefinition>(), options, cancellationToken);

	public async Task<RunInfo> RunOrResumeAsync(string pipeline, ResumeOptions? options = null, CancellationToken cancellationToken = default)
	{
		var plan = pipelines.Get(pipeline);
		var runs = await Store.ListRunsAsync(plan.Name, cancellationToken).ConfigureAwait(false);
		if (runs.Count == 0 || runs[0].Status == RunStatus.Completed)
			return await RunAsync(plan.Name, cancellationToken).ConfigureAwait(false);

		if (!runs[0].Incompatible)
			return await ResumeAsync(runs[0], options ?? new ResumeOptions(), cancellationToken).ConfigureAwait(false);

		LogIncompatible(_logger, plan.Name, runs[0].Id);
		return await RunAsync(plan.Name, cancellationToken).ConfigureAwait(false);
	}

	public Task<RunInfo> RunOrResumeAsync<TDefinition>(ResumeOptions? options = null, CancellationToken cancellationToken = default)
		where TDefinition : IPipelineDefinition
		=> RunOrResumeAsync(pipelines.NameOf<TDefinition>(), options, cancellationToken);

	public async Task<RunInfo> ReprocessAsync(Guid runId, string? from = null, CancellationToken cancellationToken = default)
	{
		var run = await Store.GetRunAsync(runId, cancellationToken).ConfigureAwait(false)
			?? throw new ArgumentException($"No run {runId}.", nameof(runId));
		if (run.Status != RunStatus.Completed)
			throw new InvalidOperationException($"Run {run.Id} is {run.Status}; resume it, reprocessing is for completed runs.");

		var plan = pipelines.Get(run.Pipeline);
		var reset = from is null ? [] : plan.StepsFrom(from);
		await claims.ClaimAsync(
				run,
				RunStatus.Completed,
				async tx =>
				{
					foreach (var step in reset)
						await tx.ResetStepAsync(step.Name, cancellationToken).ConfigureAwait(false);
				},
				cancellationToken)
			.ConfigureAwait(false);
		return await ExecuteAsync(plan, run, RunMode.Reprocessing, cancellationToken).ConfigureAwait(false);
	}

	public Task PinAsync(Guid runId, CancellationToken cancellationToken = default)
		=> Store.SetPinnedAsync(runId, true, cancellationToken);

	public Task UnpinAsync(Guid runId, CancellationToken cancellationToken = default)
		=> Store.SetPinnedAsync(runId, false, cancellationToken);

	public Task<int> CleanupAsync(string pipeline, CancellationToken cancellationToken = default)
		=> retention.CleanupAsync(pipeline, cancellationToken);

	public Task<int> CleanupAsync<TDefinition>(CancellationToken cancellationToken = default)
		where TDefinition : IPipelineDefinition
		=> retention.CleanupAsync(pipelines.NameOf<TDefinition>(), cancellationToken);

	public Task<RunStats> GetStatsAsync(Guid runId, CancellationToken cancellationToken = default)
		=> statistics.GetAsync(runId, cancellationToken);

	private async Task<RunInfo> ResumeAsync(RunInfo run, ResumeOptions options, CancellationToken cancellationToken)
	{
		if (run.Status == RunStatus.Completed)
			throw new InvalidOperationException($"Run {run.Id} is completed; nothing to resume.");

		var plan = pipelines.Get(run.Pipeline);
		await claims.ClaimAsync(run, run.Status, _ => Task.CompletedTask, cancellationToken).ConfigureAwait(false);
		return await ExecuteAsync(plan, run, RunMode.Online with { ReleaseLeases = options.ReleaseLeases, Continued = true }, cancellationToken)
			.ConfigureAwait(false);
	}

	/// <summary>The run must be claimed; it stays claimed until its summary is written.</summary>
	private async Task<RunInfo> ExecuteAsync(PipelinePlan plan, RunInfo run, RunMode mode, CancellationToken cancellationToken)
	{
		var started = services.Time.GetUtcNow();
		try
		{
			return await new RunExecution(services, statistics, plan, run, mode).RunAsync(cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			await statistics.LogSummaryAsync(run.Id, mode, services.Time.GetUtcNow() - started).ConfigureAwait(false);
			claims.Release(run.Id);
		}
	}

	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Pipeline {Pipeline}: run {RunId} failed on records the current types cannot read; a new run starts. Fix the types and resume it by id to finish it.")]
	private static partial void LogIncompatible(ILogger logger, string pipeline, Guid runId);
}
