using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Failures;
using Kumo.Fetching;
using Kumo.Pipelines;
using Kumo.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kumo.Running;

/// <summary>One run from start to final status: its fetchers, its consumers and the completion of its stages.</summary>
internal sealed partial class RunExecution
{
	private readonly RunServices _services;
	private readonly PipelinePlan _plan;
	private readonly RunInfo _run;
	private readonly RunMode _mode;
	private readonly ILogger _logger;
	private readonly FailurePolicy _failures;
	private readonly List<JournalConsumer> _consumers = [];
	private readonly List<SiteFetcher> _fetchers = [];
	private readonly List<Task> _loops = [];
	private readonly RequestLimits _limits;
	private readonly RunStatistics _statistics;
	private readonly IReadOnlyDictionary<string, SiteOptions> _sites;
	private readonly RunOptions? _options;

	public RunExecution(RunServices services, RunStatistics statistics, PipelinePlan plan, RunInfo run, RunMode mode, RunOptions? options = null)
	{
		_options = options;
		_statistics = statistics;
		_sites = plan.Sites.ToDictionary(s => s.Name, StringComparer.Ordinal);
		_limits = new RequestLimits(services.Store, plan.Sites, services.Logging.CreateLogger<RequestLimits>(), options);
		_services = services;
		_plan = plan;
		_run = run;
		_mode = mode;
		_logger = services.Logging.CreateLogger<RunExecution>();
		_failures = new FailurePolicy(
			services.Services.GetRequiredService<IKumoExceptionHandler>(),
			services.Store,
			plan.Name,
			services.Logging.CreateLogger<FailurePolicy>());
	}

	private IKumoStore Store => _services.Store;

	/// <summary>Until every stage is complete; whatever fails, the run gets its final status.</summary>
	public async Task<RunInfo> RunAsync(CancellationToken cancellationToken)
	{
		using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		RunInfo? finished;
		try
		{
			var completion = await StartAsync(stop.Token, cancellationToken).ConfigureAwait(false);
			await WaitUntilCompleteAsync(completion, cancellationToken).ConfigureAwait(false);
			await CompleteSinksAsync(cancellationToken).ConfigureAwait(false);
			await StopAsync(stop).ConfigureAwait(false);
			await Store.SetRunStatusAsync(_run.Id, RunStatus.Completed, cancellationToken).ConfigureAwait(false);
			finished = await Store.GetRunAsync(_run.Id, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception e)
		{
			await StopAsync(stop).ConfigureAwait(false);
			var status = e is OperationCanceledException && cancellationToken.IsCancellationRequested ? RunStatus.Cancelled : RunStatus.Failed;
			await Store.SetRunStatusAsync(_run.Id, status, CancellationToken.None).ConfigureAwait(false);
			if (e is JournalFormatException)
				await Store.MarkIncompatibleAsync(_run.Id, CancellationToken.None).ConfigureAwait(false);

			throw;
		}
		finally
		{
			await _consumers.Concat<object>(_fetchers).DisposeAllAsync().ConfigureAwait(false);
		}

		return finished ?? throw new InvalidOperationException($"Run {_run.Id} was deleted while it ran.");
	}

	private async Task<StageCompletion> StartAsync(CancellationToken loops, CancellationToken cancellationToken)
	{
		// Start requests already queued are skipped by fingerprint, so a resumed run gets only new ones.
		if (!_mode.Offline)
			await EnqueueStartAsync(cancellationToken).ConfigureAwait(false);

		if (_mode.ReleaseLeases)
			await ReleaseAllLeasesAsync(cancellationToken).ConfigureAwait(false);

		if (_mode.Offline)
		{
			foreach (var step in _plan.Steps.Where(s => s.Direct))
				LogDirectLeftOut(_logger, step.Name);
		}

		// Direct sinks have no journal to read: their site's fetcher feeds them.
		foreach (var step in _plan.Steps.Where(s => !s.Direct && (!_mode.Offline || !s.MakesRequests)))
		{
			var workers = await PrepareOffsetsAsync(step, cancellationToken).ConfigureAwait(false);
			for (var index = 0; index < workers; index++)
			{
				var context = Context(new Partition(index, workers));
				_consumers.Add(await ConsumerFactory.CreateAsync(_services.Services, step, context).ConfigureAwait(false));
			}
		}

		if (!_mode.Offline)
		{
			foreach (var site in _plan.Sites)
				_fetchers.Add(await SiteFetcherFactory.CreateAsync(_services.Services, _plan.Name, site, _plan.Steps, _failures, cancellationToken).ConfigureAwait(false));
		}

		var stages = new StageTracker(_plan);

		// Without the network nothing new is fetched: sites and the steps that feed them are complete.
		if (_mode.Offline)
		{
			foreach (var site in _plan.Sites)
				stages.Complete(StageKey.OfSite(site.Name));

			foreach (var step in _plan.Steps.Where(s => s.MakesRequests || s.Direct))
				stages.Complete(StageKey.OfStep(step.Name));
		}

		_loops.AddRange(_fetchers.Select(f => f.RunAsync(_run.Id, loops)));
		_loops.AddRange(_consumers.Select(c => c.RunAsync(_run.Id, stages.Completion(c.Definition.Source.Producer), loops)));
		return new StageCompletion(Store, _plan, _run.Id, _consumers, stages);
	}

	private async Task WaitUntilCompleteAsync(StageCompletion completion, CancellationToken cancellationToken)
	{
		var poll = _services.Options.PollInterval;
		var progress = new Progress(_services.Time.GetUtcNow());
		var failedReads = 0;
		while (true)
		{
			await ReportProgressAsync(progress).ConfigureAwait(false);

			if (_loops.FirstOrDefault(l => l.IsFaulted) is { } failed)
				await failed.ConfigureAwait(false);

			if (_failures.Stopped.IsFaulted)
				await _failures.Stopped.ConfigureAwait(false);

			try
			{
				await completion.AdvanceAsync(cancellationToken).ConfigureAwait(false);
				failedReads = 0;
			}
			catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
			{
				var decision = await _failures.DecideAsync(FailureKind.Read, StageRole.Runner, _plan.Name, _run.Id, e, ++failedReads)
					.ConfigureAwait(false);
				if (decision.Action == FailureAction.Stop)
					await _failures.Stopped.ConfigureAwait(false);

				await Task.Delay(decision.Action == FailureAction.Retry ? decision.Delay : poll, _services.Time, cancellationToken)
					.ConfigureAwait(false);
				continue;
			}

			if (completion.AllComplete)
				break;

			await Task.Delay(poll, _services.Time, cancellationToken).ConfigureAwait(false);
		}

		// A stop decided while the last stages completed still fails the run.
		if (_failures.Stopped.IsFaulted)
			await _failures.Stopped.ConfigureAwait(false);
	}

	// Once per sink instance: the workers of a sink given as one instance share it.
	private async Task CompleteSinksAsync(CancellationToken cancellationToken)
	{
		var sinks = _consumers.OfType<ICompletingConsumer>().Concat(_fetchers.SelectMany(f => f.Direct.Writers));
		foreach (var sink in sinks.DistinctBy(c => c.Sink, ReferenceEqualityComparer.Instance))
			await sink.CompleteAsync(_run.Id, cancellationToken).ConfigureAwait(false);
	}

	private async Task ReportProgressAsync(Progress progress)
	{
		var interval = _services.Options.ProgressInterval;
		var now = _services.Time.GetUtcNow();
		if (interval <= TimeSpan.Zero || now - progress.LastAt < interval)
			return;

		var live = _fetchers.ToDictionary(f => f.Site, f => f.TakeLive(), StringComparer.Ordinal);
		progress.Done = await _statistics.LogProgressAsync(_run.Id, _mode, now - progress.StartedAt, now - progress.LastAt, progress.Done, live).ConfigureAwait(false);
		progress.LastAt = now;
	}

	// Never throws: whatever happens here, the run still gets its final status.
	private async Task StopAsync(CancellationTokenSource stop)
	{
		await stop.CancelAsync().ConfigureAwait(false);
		try
		{
			await Task.WhenAll(_loops).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception e)
		{
			LogStopFailed(_logger, e, _run.Id);
		}

		foreach (var fetcher in _fetchers)
			await fetcher.ReleaseLeasesAsync(_run.Id).ConfigureAwait(false);
	}

	/// <summary>The step's worker count of this run: saved on its first start, so changing it later breaks no offsets.</summary>
	private async Task<int> PrepareOffsetsAsync(StepDefinition step, CancellationToken cancellationToken)
	{
		var offsets = await Store.GetOffsetsAsync(_run.Id, step.Name, cancellationToken).ConfigureAwait(false);
		if (offsets.Count > 0)
		{
			if (offsets.Count != step.Parallelism)
				LogParallelismKept(_logger, step.Name, offsets.Count, step.Parallelism);

			return offsets.Count;
		}

		var transaction = await Store.BeginAsync(_run.Id, cancellationToken).ConfigureAwait(false);
		await using (transaction.ConfigureAwait(false))
		{
			for (var index = 0; index < step.Parallelism; index++)
				await transaction.CommitOffsetAsync(step.Name, index, 0, cancellationToken).ConfigureAwait(false);

			await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
		}

		return step.Parallelism;
	}

	private ConsumerContext Context(Partition partition)
		=> new(
			Store,
			_services.Types,
			new PageLoader(Store, _services.Raw, _services.Types),
			new PayloadSerializer(_services.Types),
			_services.Time,
			_services.Options.PollInterval,
			_services.Logging,
			_failures,
			partition,
			_plan.Name,
			_limits,
			_sites);

	private async Task EnqueueStartAsync(CancellationToken cancellationToken)
	{
		// Trimmed before the transaction: trimming reads the store, which waits for an open transaction.
		// A new run given its own start goes from there alone; a resumed one takes it in besides.
		var given = _options?.Start ?? [];
		var starts = new List<(string Site, IReadOnlyList<NewRequest> Requests)>();
		foreach (var site in _plan.Sites)
		{
			var own = given.Count > 0 && !_mode.Continued ? [] : site.StartRequests;
			var all = own.Concat(given.Where(s => s.Site == site.Name).Select(s => s.Request)).Select(r => new NewRequest(r)).ToList();
			var requests = await _limits.TrimAsync(_run.Id, site.Name, all, cancellationToken).ConfigureAwait(false);
			starts.Add((site.Name, requests));
		}

		var transaction = await Store.BeginAsync(_run.Id, cancellationToken).ConfigureAwait(false);
		await using (transaction.ConfigureAwait(false))
		{
			foreach (var (site, requests) in starts)
				await transaction.EnqueueAsync(site, requests, cancellationToken).ConfigureAwait(false);

			await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
		}
	}

	private async Task ReleaseAllLeasesAsync(CancellationToken cancellationToken)
	{
		const int Batch = 500;
		foreach (var site in _plan.Sites)
		{
			IReadOnlyList<QueuedRequest> leased;
			do
			{
				leased = await Store.ListRequestsAsync(_run.Id, site.Name, RequestStatus.Leased, Batch, cancellationToken).ConfigureAwait(false);
				var transaction = await Store.BeginAsync(_run.Id, cancellationToken).ConfigureAwait(false);
				await using (transaction.ConfigureAwait(false))
				{
					foreach (var request in leased)
						await transaction.ReleaseAsync(request.Id, request.LeasedUntil!.Value, cancellationToken).ConfigureAwait(false);

					await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
				}
			}
			while (leased.Count == Batch);
		}
	}

	[LoggerMessage(Level = LogLevel.Warning, Message = "Step {Step} keeps {Saved} workers in this run; the new value {Configured} applies from the next run.")]
	private static partial void LogParallelismKept(ILogger logger, string step, int saved, int configured);

	[LoggerMessage(Level = LogLevel.Warning, Message = "Direct sink {Step} is left out of reprocessing: its pages come only from the fetcher.")]
	private static partial void LogDirectLeftOut(ILogger logger, string step);

	[LoggerMessage(Level = LogLevel.Error, Message = "A loop of run {RunId} failed while the run was stopping.")]
	private static partial void LogStopFailed(ILogger logger, Exception exception, Guid runId);

	private sealed class Progress(DateTimeOffset startedAt)
	{
		public DateTimeOffset StartedAt { get; } = startedAt;

		public DateTimeOffset LastAt { get; set; } = startedAt;

		public int Done { get; set; }
	}
}
