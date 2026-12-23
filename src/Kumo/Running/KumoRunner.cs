using Kumo.Abstractions.Storage;
using Kumo.Pipelines;

namespace Kumo.Running;

/// <summary>Entry points; a run itself is a <see cref="RunExecution"/>.</summary>
internal sealed class KumoRunner(
	KumoPipelines pipelines,
	RunServices services,
	RunClaims claims,
	RunStatistics statistics,
	RunRetention retention) : IKumoRunner
{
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
		return await ExecuteAsync(plan, run, RunMode.Online with { ReleaseLeases = options.ReleaseLeases }, cancellationToken)
			.ConfigureAwait(false);
	}

	/// <summary>The run must be claimed; it stays claimed until its summary is written.</summary>
	private async Task<RunInfo> ExecuteAsync(PipelinePlan plan, RunInfo run, RunMode mode, CancellationToken cancellationToken)
	{
		try
		{
			return await new RunExecution(services, statistics, plan, run, mode).RunAsync(cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			await statistics.LogSummaryAsync(run.Id).ConfigureAwait(false);
			claims.Release(run.Id);
		}
	}
}
