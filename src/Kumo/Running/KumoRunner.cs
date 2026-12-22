using System.Collections.Concurrent;
using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Failures;
using Kumo.Fetching;
using Kumo.Fetching.Verdicts;
using Kumo.Pipelines;
using Kumo.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kumo.Running;

/// <summary>Runs every site's fetcher and every step's consumer until every stage is complete.</summary>
internal sealed partial class KumoRunner(
	IServiceProvider services,
	KumoPipelines pipelines,
	IKumoStore store,
	IRawStore raw,
	TypeRegistry types,
	KumoOptions options,
	TimeProvider time) : IKumoRunner
{
	private readonly ConcurrentDictionary<Guid, byte> _active = new();

	public async Task<RunInfo> RunAsync(string pipeline, CancellationToken cancellationToken = default)
	{
		var definition = pipelines.Get(pipeline);
		var run = await store.CreateRunAsync(definition.Name, cancellationToken).ConfigureAwait(false);
		Claim(run.Id);
		return await ExecuteAsync(definition, run, releaseLeases: false, reprocess: false, cancellationToken).ConfigureAwait(false);
	}

	public Task<RunInfo> RunAsync<TDefinition>(CancellationToken cancellationToken = default)
		where TDefinition : IPipelineDefinition
		=> RunAsync(pipelines.NameOf<TDefinition>(), cancellationToken);

	public async Task<RunInfo> ResumeAsync(Guid runId, ResumeOptions? options = null, CancellationToken cancellationToken = default)
	{
		var run = await store.GetRunAsync(runId, cancellationToken).ConfigureAwait(false)
			?? throw new ArgumentException($"No run {runId}.", nameof(runId));
		return await ResumeAsync(run, options ?? new ResumeOptions(), cancellationToken).ConfigureAwait(false);
	}

	public async Task<RunInfo> ResumeAsync(string pipeline, ResumeOptions? options = null, CancellationToken cancellationToken = default)
	{
		var runs = await store.ListRunsAsync(pipelines.Get(pipeline).Name, cancellationToken).ConfigureAwait(false);
		var run = runs.Count > 0 ? runs[0] : throw new InvalidOperationException($"Pipeline '{pipeline}' has no runs to resume.");
		return await ResumeAsync(run, options ?? new ResumeOptions(), cancellationToken).ConfigureAwait(false);
	}

	public Task<RunInfo> ResumeAsync<TDefinition>(ResumeOptions? options = null, CancellationToken cancellationToken = default)
		where TDefinition : IPipelineDefinition
		=> ResumeAsync(pipelines.NameOf<TDefinition>(), options, cancellationToken);

	public Task<int> CleanupAsync<TDefinition>(CancellationToken cancellationToken = default)
		where TDefinition : IPipelineDefinition
		=> CleanupAsync(pipelines.NameOf<TDefinition>(), cancellationToken);

	private async Task<RunInfo> ResumeAsync(RunInfo run, ResumeOptions options, CancellationToken cancellationToken)
	{
		if (run.Status == RunStatus.Completed)
			throw new InvalidOperationException($"Run {run.Id} is completed; nothing to resume.");

		var definition = pipelines.Get(run.Pipeline);
		await ClaimAsync(run, run.Status, _ => Task.CompletedTask, cancellationToken).ConfigureAwait(false);
		return await ExecuteAsync(definition, run, options.ReleaseLeases, reprocess: false, cancellationToken).ConfigureAwait(false);
	}

	public async Task<RunInfo> ReprocessAsync(Guid runId, string? from = null, CancellationToken cancellationToken = default)
	{
		var run = await store.GetRunAsync(runId, cancellationToken).ConfigureAwait(false)
			?? throw new ArgumentException($"No run {runId}.", nameof(runId));
		if (run.Status != RunStatus.Completed)
			throw new InvalidOperationException($"Run {run.Id} is {run.Status}; resume it, reprocessing is for completed runs.");

		var definition = pipelines.Get(run.Pipeline);
		var reset = from is null ? [] : Downstream(definition, from);
		await ClaimAsync(
				run,
				RunStatus.Completed,
				async tx =>
				{
					foreach (var step in reset)
						await tx.ResetStepAsync(step, cancellationToken).ConfigureAwait(false);
				},
				cancellationToken)
			.ConfigureAwait(false);
		return await ExecuteAsync(definition, run, releaseLeases: false, reprocess: true, cancellationToken).ConfigureAwait(false);
	}

	private void Claim(Guid runId)
	{
		if (!_active.TryAdd(runId, 0))
			throw new InvalidOperationException($"Run {runId} is already running in this process.");
	}

	/// <summary>Claims the run in this process, then in one transaction moves it from <paramref name="expected"/> to Running with <paramref name="prepare"/>.</summary>
	private async Task ClaimAsync(RunInfo run, RunStatus expected, Func<IKumoTransaction, Task> prepare, CancellationToken cancellationToken)
	{
		Claim(run.Id);
		try
		{
			await store.RunAsync(
					run.Id,
					async tx =>
					{
						if (!await tx.ChangeRunStatusAsync(expected, RunStatus.Running, cancellationToken).ConfigureAwait(false))
							throw new InvalidOperationException($"Run {run.Id} is no longer {expected}; it changed meanwhile.");

						await prepare(tx).ConfigureAwait(false);
					},
					cancellationToken)
				.ConfigureAwait(false);
		}
		catch
		{
			_active.TryRemove(run.Id, out _);
			throw;
		}
	}

	/// <summary>The step and every step that reads, directly or not, what it writes.</summary>
	private static List<string> Downstream(PipelinePlan definition, string from)
	{
		var start = definition.Steps.FirstOrDefault(s => s.Name == from)
			?? throw new ArgumentException(
				$"Pipeline '{definition.Name}' has no step '{from}'; there are: {string.Join(", ", definition.Steps.Select(s => s.Name))}.",
				nameof(from));
		if (start is NavigateStep or FeedStep)
			throw new ArgumentException($"Step '{from}' makes requests; reprocessing runs without the network.", nameof(from));

		var steps = new List<StepDefinition> { start };
		for (var i = 0; i < steps.Count; i++)
			steps.AddRange(definition.Steps.Where(s => s.Source.Step == steps[i].Name && !steps.Contains(s)));

		if (steps.Find(s => s is FeedStep) is { } feed)
			throw new InvalidOperationException($"Reprocessing from '{from}' would reach StartFrom '{feed.Name}', which needs the network.");

		return [.. steps.Select(s => s.Name)];
	}

	private async Task<RunInfo> ExecuteAsync(
		PipelinePlan definition,
		RunInfo run,
		bool releaseLeases,
		bool reprocess,
		CancellationToken cancellationToken)
	{
		using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		var loops = new List<Task>();
		var consumers = new List<JournalConsumer>();
		var fetchers = new List<SiteFetcher>();
		var logging = services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance;
		var failures = new FailurePolicy(
			services.GetRequiredService<IKumoExceptionHandler>(),
			store,
			definition.Name,
			logging.CreateLogger<FailurePolicy>());
		RunInfo? finished = null;

		// Everything after the run exists is inside the try: whatever fails, the run gets a final status.
		try
		{
			// Start requests already queued are skipped by fingerprint, so a resumed run gets only new ones.
			if (!reprocess)
				await EnqueueStartAsync(run.Id, definition, cancellationToken).ConfigureAwait(false);

			if (releaseLeases)
				await ReleaseAllLeasesAsync(run.Id, definition, cancellationToken).ConfigureAwait(false);

			foreach (var step in definition.Steps.Where(s => !reprocess || !MakesRequests(s)))
			{
				var workers = await PrepareOffsetsAsync(run.Id, step, logging, cancellationToken).ConfigureAwait(false);
				for (var index = 0; index < workers; index++)
					consumers.Add(await ConsumerFactory.CreateAsync(services, step, Context(failures, new Partition(index, workers))).ConfigureAwait(false));
			}

			if (!reprocess)
			{
				foreach (var site in definition.Sites)
					fetchers.Add(await SiteFetcherFactory.CreateAsync(services, definition.Name, site, failures).ConfigureAwait(false));
			}

			var stages = new StageTracker(definition);

			// Without the network nothing new is fetched: sites and the steps that feed them are complete.
			if (reprocess)
			{
				foreach (var site in definition.Sites)
					stages.Complete(StageKey.OfSite(site.Name));

				foreach (var step in definition.Steps.Where(MakesRequests))
					stages.Complete(StageKey.OfStep(step.Name));
			}

			loops.AddRange(fetchers.Select(f => f.RunAsync(run.Id, stop.Token)));
			loops.AddRange(consumers.Select(c => c.RunAsync(run.Id, stages.Completion(c.Definition.Source.Producer), stop.Token)));

			var failedReads = 0;
			while (true)
			{
				if (loops.FirstOrDefault(l => l.IsFaulted) is { } failed)
					await failed.ConfigureAwait(false);

				if (failures.Stopped.IsFaulted)
					await failures.Stopped.ConfigureAwait(false);

				try
				{
					await AdvanceAsync(run.Id, definition, consumers, stages, cancellationToken).ConfigureAwait(false);
					failedReads = 0;
				}
				catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
				{
					var decision = await failures.DecideAsync(FailureKind.Read, StageRole.Runner, definition.Name, run.Id, e, ++failedReads)
						.ConfigureAwait(false);
					if (decision.Action == FailureAction.Stop)
						await failures.Stopped.ConfigureAwait(false);

					var delay = decision.Action == FailureAction.Retry ? decision.Delay : options.PollInterval;
					await Task.Delay(delay, time, cancellationToken).ConfigureAwait(false);
					continue;
				}

				if (stages.AllComplete)
					break;

				await Task.Delay(options.PollInterval, time, cancellationToken).ConfigureAwait(false);
			}

			// A stop decided while the last stages completed still fails the run.
			if (failures.Stopped.IsFaulted)
				await failures.Stopped.ConfigureAwait(false);

			await StopAsync(stop, loops, fetchers, run.Id, logging).ConfigureAwait(false);
			await store.SetRunStatusAsync(run.Id, RunStatus.Completed, cancellationToken).ConfigureAwait(false);
			finished = await store.GetRunAsync(run.Id, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception e)
		{
			await StopAsync(stop, loops, fetchers, run.Id, logging).ConfigureAwait(false);
			var status = e is OperationCanceledException && cancellationToken.IsCancellationRequested ? RunStatus.Cancelled : RunStatus.Failed;
			await store.SetRunStatusAsync(run.Id, status, CancellationToken.None).ConfigureAwait(false);
			throw;
		}
		finally
		{
			await consumers.Concat<object>(fetchers).DisposeAllAsync().ConfigureAwait(false);
			await LogSummaryAsync(run.Id, logging).ConfigureAwait(false);
			_active.TryRemove(run.Id, out _);
		}

		return finished ?? throw new InvalidOperationException($"Run {run.Id} was deleted while it ran.");
	}

	public Task PinAsync(Guid runId, CancellationToken cancellationToken = default)
		=> store.SetPinnedAsync(runId, true, cancellationToken);

	public Task UnpinAsync(Guid runId, CancellationToken cancellationToken = default)
		=> store.SetPinnedAsync(runId, false, cancellationToken);

	public async Task<int> CleanupAsync(string pipeline, CancellationToken cancellationToken = default)
	{
		var definition = pipelines.Get(pipeline);
		var runs = await store.ListRunsAsync(definition.Name, cancellationToken).ConfigureAwait(false);
		var deleted = 0;
		foreach (var run in definition.Retention.ToDelete(runs, time.GetUtcNow()).Where(r => !_active.ContainsKey(r.Id)))
		{
			await store.DeleteRunAsync(run.Id, cancellationToken).ConfigureAwait(false);
			deleted++;
		}

		return deleted;
	}

	public async Task<RunStats> GetStatsAsync(Guid runId, CancellationToken cancellationToken = default)
	{
		var run = await store.GetRunAsync(runId, cancellationToken).ConfigureAwait(false)
			?? throw new ArgumentException($"No run {runId}.", nameof(runId));
		var definition = pipelines.Get(run.Pipeline);

		var sites = new Dictionary<string, QueueCounts>(StringComparer.Ordinal);
		foreach (var site in definition.Sites)
			sites[site.Name] = await store.CountAsync(runId, site.Name, cancellationToken).ConfigureAwait(false);

		var failures = await store.CountFailuresAsync(runId, cancellationToken).ConfigureAwait(false);
		var steps = new List<StepStats>();
		foreach (var step in definition.Steps)
		{
			long? output = step is ProcessStep ? await store.LastSeqAsync(runId, step.Name, cancellationToken).ConfigureAwait(false) : null;
			var skipped = failures.Where(f => f.Stage == step.Name && f.Kind == FailureKind.Entry && f.Action == FailureAction.Skip).Sum(f => f.Count);
			steps.Add(new StepStats(step.Name, step.Role, output, skipped));
		}

		var duration = (run.FinishedAt ?? time.GetUtcNow()) - run.StartedAt;
		return new RunStats(run.Id, run.Pipeline, run.Status, duration, sites, steps, failures.Sum(f => f.Count));
	}

	// The summary may not change how the run ended.
	private async Task LogSummaryAsync(Guid runId, ILoggerFactory logging)
	{
		var logger = logging.CreateLogger<KumoRunner>();
		if (!logger.IsEnabled(LogLevel.Information))
			return;

		try
		{
			var stats = await GetStatsAsync(runId, CancellationToken.None).ConfigureAwait(false);
			var done = stats.Sites.Values.Sum(c => c.Done);
			var failed = stats.Sites.Values.Sum(c => c.Failed);
			var rejected = stats.Sites.Values.Sum(c => c.Rejected);
			var items = string.Join(", ", stats.Steps.Where(s => s.Output is not null).Select(s => $"{s.Name} {s.Output}"));
			LogSummary(logger, stats.RunId, stats.Pipeline, stats.Status, stats.Duration, done, failed, rejected, items, stats.Failures);
		}
		catch (Exception e)
		{
			LogSummaryFailed(logger, e, runId);
		}
	}

	/// <summary>The step's worker count of this run: saved on its first start, so changing it later breaks no offsets.</summary>
	private async Task<int> PrepareOffsetsAsync(Guid runId, StepDefinition step, ILoggerFactory logging, CancellationToken cancellationToken)
	{
		var offsets = await store.GetOffsetsAsync(runId, step.Name, cancellationToken).ConfigureAwait(false);
		if (offsets.Count > 0)
		{
			if (offsets.Count != step.Parallelism)
				LogParallelismKept(logging.CreateLogger<KumoRunner>(), step.Name, offsets.Count, step.Parallelism);

			return offsets.Count;
		}

		var transaction = await store.BeginAsync(runId, cancellationToken).ConfigureAwait(false);
		await using (transaction.ConfigureAwait(false))
		{
			for (var index = 0; index < step.Parallelism; index++)
				await transaction.CommitOffsetAsync(step.Name, index, 0, cancellationToken).ConfigureAwait(false);

			await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
		}

		return step.Parallelism;
	}

	private static bool MakesRequests(StepDefinition step) => step is NavigateStep or FeedStep;

	private ConsumerContext Context(FailurePolicy failures, Partition partition)
		=> new(
			store,
			types,
			new PageLoader(store, raw, types),
			new PayloadSerializer(types),
			time,
			options.PollInterval,
			services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance,
			failures,
			partition);

	private async Task EnqueueStartAsync(Guid runId, PipelinePlan definition, CancellationToken cancellationToken)
	{
		var transaction = await store.BeginAsync(runId, cancellationToken).ConfigureAwait(false);
		await using (transaction.ConfigureAwait(false))
		{
			foreach (var site in definition.Sites)
				await transaction.EnqueueAsync(site.Name, site.StartRequests.Select(r => new NewRequest(r)), cancellationToken)
					.ConfigureAwait(false);

			await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
		}
	}

	/// <summary>Marks what became complete, from sources to consumers, until a pass changes nothing.</summary>
	private async Task AdvanceAsync(
		Guid runId,
		PipelinePlan definition,
		IReadOnlyList<JournalConsumer> consumers,
		StageTracker stages,
		CancellationToken cancellationToken)
	{
		bool changed;
		do
		{
			changed = false;

			foreach (var site in definition.Sites.Where(s => !stages.IsComplete(StageKey.OfSite(s.Name))))
			{
				if (consumers.Any(c => c.Definition is FeedStep feed && feed.Site == site.Name && !stages.IsComplete(StageKey.OfStep(c.Name))))
					continue;

				var navigators = consumers.Where(c => c.Definition is NavigateStep && c.Definition.Source.Site == site.Name).ToList();
				if (!await IsSiteQuietAsync(runId, site.Name, navigators, cancellationToken).ConfigureAwait(false))
					continue;

				stages.Complete(StageKey.OfSite(site.Name));
				foreach (var navigator in navigators)
					stages.Complete(StageKey.OfStep(navigator.Name));

				changed = true;
			}

			foreach (var step in consumers.GroupBy(c => c.Name).Where(g => !stages.IsComplete(StageKey.OfStep(g.Key))))
			{
				// A complete source no longer grows, so one look at the offsets is enough.
				if (!stages.IsComplete(step.First().Definition.Source.Producer)
					|| !(await ProgressAsync(runId, [.. step], cancellationToken).ConfigureAwait(false)).All(p => p.CaughtUp))
					continue;

				stages.Complete(StageKey.OfStep(step.Key));
				changed = true;
			}
		}
		while (changed);
	}

	// Checked twice, so requests a navigator queued between the checks are not missed.
	private async Task<bool> IsSiteQuietAsync(
		Guid runId,
		string site,
		IReadOnlyList<JournalConsumer> navigators,
		CancellationToken cancellationToken)
	{
		var before = await ProgressAsync(runId, navigators, cancellationToken).ConfigureAwait(false);
		if (!before.All(p => p.CaughtUp)
			|| !(await store.CountAsync(runId, site, cancellationToken).ConfigureAwait(false)).IsIdle)
			return false;

		var after = await ProgressAsync(runId, navigators, cancellationToken).ConfigureAwait(false);
		return before.SequenceEqual(after);
	}

	private static async Task<List<ConsumerProgress>> ProgressAsync(
		Guid runId,
		IReadOnlyList<JournalConsumer> consumers,
		CancellationToken cancellationToken)
	{
		var progress = new List<ConsumerProgress>(consumers.Count);
		foreach (var consumer in consumers)
			progress.Add(await consumer.ProgressAsync(runId, cancellationToken).ConfigureAwait(false));

		return progress;
	}

	// Never throws: whatever happens here, the run still gets its final status.
	private static async Task StopAsync(
		CancellationTokenSource stop,
		IReadOnlyList<Task> loops,
		IReadOnlyList<SiteFetcher> fetchers,
		Guid runId,
		ILoggerFactory logging)
	{
		await stop.CancelAsync().ConfigureAwait(false);
		try
		{
			await Task.WhenAll(loops).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception e)
		{
			LogStopFailed(logging.CreateLogger<KumoRunner>(), e, runId);
		}

		foreach (var fetcher in fetchers)
			await fetcher.ReleaseLeasesAsync(runId).ConfigureAwait(false);
	}

	private async Task ReleaseAllLeasesAsync(Guid runId, PipelinePlan definition, CancellationToken cancellationToken)
	{
		foreach (var site in definition.Sites)
		{
			IReadOnlyList<QueuedRequest> leased;
			do
			{
				leased = await store.ListRequestsAsync(runId, site.Name, RequestStatus.Leased, 500, cancellationToken).ConfigureAwait(false);
				var transaction = await store.BeginAsync(runId, cancellationToken).ConfigureAwait(false);
				await using (transaction.ConfigureAwait(false))
				{
					foreach (var request in leased)
						await transaction.ReleaseAsync(request.Id, request.LeasedUntil!.Value, cancellationToken).ConfigureAwait(false);

					await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
				}
			}
			while (leased.Count == 500);
		}
	}

	[LoggerMessage(Level = LogLevel.Warning, Message = "Step {Step} keeps {Saved} workers in this run; the new value {Configured} applies from the next run.")]
	private static partial void LogParallelismKept(ILogger logger, string step, int saved, int configured);

	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Run {RunId} of {Pipeline}: {Status} in {Duration}; requests {Done} done, {Failed} failed, {Rejected} rejected; items: {Items}; failures {Failures}.")]
	private static partial void LogSummary(
		ILogger logger,
		Guid runId,
		string pipeline,
		RunStatus status,
		TimeSpan duration,
		int done,
		int failed,
		int rejected,
		string items,
		int failures);

	[LoggerMessage(Level = LogLevel.Warning, Message = "The summary of run {RunId} failed; the run itself is not affected.")]
	private static partial void LogSummaryFailed(ILogger logger, Exception exception, Guid runId);

	[LoggerMessage(Level = LogLevel.Error, Message = "A loop of run {RunId} failed while the run was stopping.")]
	private static partial void LogStopFailed(ILogger logger, Exception exception, Guid runId);
}
