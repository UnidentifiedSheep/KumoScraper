using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Fetching.Verdicts;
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
	private readonly RunCompatibility _compatibility = new(services.Store, services.Types);

	private const int ScanLimit = 1_000_000;

	private IKumoStore Store => services.Store;

	public Task<RunInfo> RunAsync(string pipeline, CancellationToken cancellationToken = default)
		=> RunAsync(pipeline, new RunOptions(), cancellationToken);

	public async Task<RunInfo> RunAsync(string pipeline, RunOptions options, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(options);

		var plan = pipelines.Get(pipeline);
		EnsureSites(plan, options);
		var run = await Store.CreateRunAsync(plan.Name, RunDefinition.Of(plan, services.Types), cancellationToken).ConfigureAwait(false);
		claims.Claim(run.Id);
		return await ExecuteAsync(plan, run, RunMode.Online, options, cancellationToken).ConfigureAwait(false);
	}

	public Task<RunInfo> RunAsync<TDefinition>(CancellationToken cancellationToken = default)
		where TDefinition : IPipelineDefinition
		=> RunAsync(pipelines.NameOf<TDefinition>(), cancellationToken);

	public Task<RunInfo> RunAsync<TDefinition>(RunOptions options, CancellationToken cancellationToken = default)
		where TDefinition : IPipelineDefinition
		=> RunAsync(pipelines.NameOf<TDefinition>(), options, cancellationToken);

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
		options ??= new ResumeOptions();
		if (runs.Count == 0 || runs[0].Status == RunStatus.Completed)
			return await RunAsync(plan.Name, options, cancellationToken).ConfigureAwait(false);

		var latest = runs[0];
		if (latest.Incompatible)
		{
			LogIncompatible(_logger, plan.Name, latest.Id);
			return await RunAsync(plan.Name, options, cancellationToken).ConfigureAwait(false);
		}

		var problems = await _compatibility.CheckAsync(plan, latest, RunMode.Online, [], cancellationToken).ConfigureAwait(false);
		if (problems.Count == 0)
			return await ContinueAsync(plan, latest, options, cancellationToken).ConfigureAwait(false);

		// Marked, so the next start does not look again; resuming it by id clears the mark.
		await Store.MarkIncompatibleAsync(latest.Id, cancellationToken).ConfigureAwait(false);
		LogCannotContinue(_logger, plan.Name, latest.Id, string.Join("; ", problems));
		return await RunAsync(plan.Name, options, cancellationToken).ConfigureAwait(false);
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
		var problems = await _compatibility.CheckAsync(plan, run, RunMode.Reprocessing, [.. reset.Select(s => s.Name)], cancellationToken)
			.ConfigureAwait(false);
		if (problems.Count > 0)
			throw new IncompatibleRunException(run.Id, problems);

		await claims.ClaimAsync(
				run,
				RunStatus.Completed,
				async tx =>
				{
					foreach (var step in reset)
						await tx.ResetStepAsync(step.Name, cancellationToken).ConfigureAwait(false);

					await tx.SetDefinitionAsync(RunDefinition.Of(plan, services.Types), cancellationToken).ConfigureAwait(false);
				},
				cancellationToken)
			.ConfigureAwait(false);
		return await ExecuteAsync(plan, run, RunMode.Reprocessing, null, cancellationToken).ConfigureAwait(false);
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

	public async Task<IReadOnlyList<QueuedRequest>> ListRequestsAsync(
		Guid runId,
		RequestStatus status,
		string? site = null,
		int limit = 1000,
		CancellationToken cancellationToken = default)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

		var plan = await PlanOfAsync(runId, cancellationToken).ConfigureAwait(false);
		var requests = new List<QueuedRequest>();
		foreach (var name in SitesOf(plan, site))
		{
			if (requests.Count >= limit)
				break;

			requests.AddRange(await Store.ListRequestsAsync(runId, name, status, limit - requests.Count, cancellationToken).ConfigureAwait(false));
		}

		return requests;
	}

	public async Task<int> RequeueAsync(
		Guid runId,
		RequestStatus status,
		Func<QueuedRequest, bool>? which = null,
		CancellationToken cancellationToken = default)
	{
		if (status is RequestStatus.Pending or RequestStatus.Leased)
			throw new ArgumentException($"Only finished requests are requeued, not {status} ones.", nameof(status));

		var run = await Store.GetRunAsync(runId, cancellationToken).ConfigureAwait(false)
			?? throw new ArgumentException($"No run {runId}.", nameof(runId));

		// Its sinks are done: a file sink would be replaced by what comes now alone.
		if (run.Status == RunStatus.Completed)
			throw new InvalidOperationException($"Run {run.Id} is completed and its sinks are done; take the requests into a new run with RunOptions.StartWith.");

		// A site of a going run that is complete never reopens, so they would wait for ever.
		if (claims.IsActive(run.Id))
			throw new InvalidOperationException($"Run {run.Id} is going on in this process; requeue its requests once it stopped.");

		var requeued = 0;
		foreach (var site in pipelines.Get(run.Pipeline).Sites)
		{
			var chosen = (await Store.ListRequestsAsync(runId, site.Name, status, ScanLimit, cancellationToken).ConfigureAwait(false))
				.Where(r => which?.Invoke(r) ?? true)
				.ToList();
			foreach (var batch in chosen.Chunk(500))
			{
				var now = services.Time.GetUtcNow();
				await Store.RunAsync(
						runId,
						async tx =>
						{
							foreach (var request in batch)
								await tx.RestartAsync(request.Id, now, cancellationToken).ConfigureAwait(false);
						},
						cancellationToken)
					.ConfigureAwait(false);
			}

			requeued += chosen.Count;
		}

		return requeued;
	}

	public async Task<IReadOnlyList<RejectedResponse>> ListRejectedResponsesAsync(
		Guid runId,
		string site,
		int limit = 100,
		CancellationToken cancellationToken = default)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

		var plan = await PlanOfAsync(runId, cancellationToken).ConfigureAwait(false);
		var name = SitesOf(plan, site).Single();
		var requests = new RequestSerializer(services.Types);
		var kept = new List<RejectedResponse>();
		foreach (var page in services.Types.Types.Where(t => typeof(Page).IsAssignableFrom(t)))
		{
			var stage = RejectedResponses.StageOf(services.Types, name, page);
			foreach (var entry in await Store.ReadAsync(runId, stage, 0, limit, Partition.All, cancellationToken).ConfigureAwait(false))
			{
				var record = PageJournal.Read(entry);
				var body = record.RawKey is { } key ? await services.Raw.GetAsync(key, cancellationToken).ConfigureAwait(false) : default;
				var response = new Response
				{
					Request = requests.Deserialize(record.Request),
					Url = new Uri(record.Url),
					StatusCode = record.StatusCode,
					Headers = record.Headers,
					Body = body,
					FetchedAt = record.FetchedAt,
				};
				kept.Add(new RejectedResponse(response, record.Reason ?? "", record.Proxy));
			}
		}

		return [.. kept.OrderBy(k => k.Response.FetchedAt).Take(limit)];
	}

	private async Task<RunInfo> ResumeAsync(RunInfo run, ResumeOptions options, CancellationToken cancellationToken)
	{
		if (run.Status == RunStatus.Completed)
			throw new InvalidOperationException($"Run {run.Id} is completed; nothing to resume.");

		var plan = pipelines.Get(run.Pipeline);
		var problems = await _compatibility.CheckAsync(plan, run, RunMode.Online, [], cancellationToken).ConfigureAwait(false);
		if (problems.Count > 0)
			throw new IncompatibleRunException(run.Id, problems);

		return await ContinueAsync(plan, run, options, cancellationToken).ConfigureAwait(false);
	}

	// From now on the run goes on with this pipeline: the next resume is checked against it.
	private async Task<RunInfo> ContinueAsync(PipelinePlan plan, RunInfo run, ResumeOptions options, CancellationToken cancellationToken)
	{
		var definition = RunDefinition.Of(plan, services.Types);
		await claims.ClaimAsync(run, run.Status, tx => tx.SetDefinitionAsync(definition, cancellationToken), cancellationToken).ConfigureAwait(false);
		EnsureSites(plan, options);
		return await ExecuteAsync(plan, run, RunMode.Online with { ReleaseLeases = options.ReleaseLeases, Continued = true }, options, cancellationToken)
			.ConfigureAwait(false);
	}

	private static void EnsureSites(PipelinePlan plan, RunOptions options)
	{
		if (options.Start.FirstOrDefault(s => !plan.Sites.Any(site => site.Name == s.Site)) is { Site: { } unknown })
			throw new ArgumentException($"Pipeline '{plan.Name}' has no site '{unknown}' to start from.", nameof(options));
	}

	private static IEnumerable<string> SitesOf(PipelinePlan plan, string? site)
		=> site is null
			? plan.Sites.Select(s => s.Name)
			: plan.Sites.Any(s => s.Name == site)
				? [site]
				: throw new ArgumentException($"Pipeline '{plan.Name}' has no site '{site}'.", nameof(site));

	private async Task<PipelinePlan> PlanOfAsync(Guid runId, CancellationToken cancellationToken)
	{
		var run = await Store.GetRunAsync(runId, cancellationToken).ConfigureAwait(false)
			?? throw new ArgumentException($"No run {runId}.", nameof(runId));
		return pipelines.Get(run.Pipeline);
	}

	/// <summary>The run must be claimed; it stays claimed until its summary is written.</summary>
	private async Task<RunInfo> ExecuteAsync(PipelinePlan plan, RunInfo run, RunMode mode, RunOptions? options, CancellationToken cancellationToken)
	{
		var started = services.Time.GetUtcNow();
		try
		{
			return await new RunExecution(services, statistics, plan, run, mode, options).RunAsync(cancellationToken).ConfigureAwait(false);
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

	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Pipeline {Pipeline}: run {RunId} cannot go on with the pipeline as it is now ({Reasons}); a new run starts. Bring the steps back and resume it by id to finish it.")]
	private static partial void LogCannotContinue(ILogger logger, string pipeline, Guid runId, string reasons);
}
