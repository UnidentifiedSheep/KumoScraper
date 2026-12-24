using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kumo.Running;

internal sealed partial class RunStatistics(
	KumoPipelines pipelines,
	IKumoStore store,
	TypeRegistry types,
	TimeProvider time,
	ILogger<RunStatistics>? logger = null)
{
	private readonly ILogger _logger = logger ?? NullLogger<RunStatistics>.Instance;

	public async Task<RunStats> GetAsync(Guid runId, CancellationToken cancellationToken)
	{
		var run = await store.GetRunAsync(runId, cancellationToken).ConfigureAwait(false)
			?? throw new ArgumentException($"No run {runId}.", nameof(runId));
		var plan = pipelines.Get(run.Pipeline);

		var sites = new Dictionary<string, QueueCounts>(StringComparer.Ordinal);
		foreach (var site in plan.Sites)
			sites[site.Name] = await store.CountAsync(runId, site.Name, cancellationToken).ConfigureAwait(false);

		var failures = await store.CountFailuresAsync(runId, cancellationToken).ConfigureAwait(false);
		var steps = new List<StepStats>();
		foreach (var step in plan.Steps)
		{
			long? output = step is Pipelines.ProcessStep ? await store.LastSeqAsync(runId, step.Name, cancellationToken).ConfigureAwait(false) : null;
			var skipped = failures.Where(f => f.Stage == step.Name && f.Kind == FailureKind.Entry && f.Action == FailureAction.Skip).Sum(f => f.Count);
			// A direct sink reads no journal; each page it wrote got an entry in its site's journal.
			var read = step.Direct
				? await store.LastSeqAsync(runId, step.Source.Stage(types), cancellationToken).ConfigureAwait(false) + skipped
				: Read(await store.GetOffsetsAsync(runId, step.Name, cancellationToken).ConfigureAwait(false));
			steps.Add(new StepStats(step.Name, step.Role, output, read, skipped));
		}

		var duration = (run.FinishedAt ?? time.GetUtcNow()) - run.StartedAt;
		return new RunStats(run.Id, run.Pipeline, run.Status, duration, sites, steps, failures.Sum(f => f.Count));
	}

	// Reprocessing passes direct sinks by: what they wrote came from the fetcher in the run itself.
	private string Items(RunStats stats, RunMode mode)
	{
		var direct = mode.Offline ? pipelines.Get(stats.Pipeline).Steps.Where(s => s.Direct).Select(s => s.Name).ToHashSet(StringComparer.Ordinal) : [];
		return string.Join(", ", stats.Steps.Select(s => direct.Contains(s.Name) ? $"{s.Name} skipped (Direct)" : s.Line).OfType<string>());
	}

	// Seqs of a journal have no gaps, so a worker at offset p has read every entry of its partition up to p.
	private static long Read(IReadOnlyDictionary<int, long> offsets)
	{
		var workers = offsets.Count;
		return offsets.Sum(o =>
		{
			var first = o.Key == 0 ? workers : o.Key;
			return o.Value >= first ? ((o.Value - first) / workers) + 1 : 0;
		});
	}

	/// <summary>One line at Information while the run goes on; never throws. Returns requests done so far, for the next rate.</summary>
	public async Task<int> LogProgressAsync(Guid runId, RunMode mode, TimeSpan elapsed, TimeSpan sinceLast, int doneBefore)
	{
		if (!_logger.IsEnabled(LogLevel.Information))
			return doneBefore;

		try
		{
			var stats = await GetAsync(runId, CancellationToken.None).ConfigureAwait(false);
			var done = stats.Sites.Values.Sum(c => c.Done + c.Rejected + c.Failed);
			var rps = sinceLast > TimeSpan.Zero ? (done - doneBefore) / sinceLast.TotalSeconds : 0;
			var sites = string.Join("; ", stats.Sites.Select(s => $"{s.Key} {s.Value.Done} done, {s.Value.Pending} pending, {s.Value.Leased} leased, {s.Value.Failed} failed"));
			var items = Items(stats, mode);
			LogProgress(_logger, stats.RunId, stats.Pipeline, elapsed, sites, rps, items, stats.Failures);
			return done;
		}
		catch (Exception e)
		{
			LogSummaryFailed(_logger, e, runId);
			return doneBefore;
		}
	}

	/// <summary>One line at Information; never throws, so it cannot change how the run ended.</summary>
	/// <param name="elapsed">This execution's time; a continued run also tells how long since it began.</param>
	public async Task LogSummaryAsync(Guid runId, RunMode mode, TimeSpan elapsed)
	{
		if (!_logger.IsEnabled(LogLevel.Information))
			return;

		try
		{
			var stats = await GetAsync(runId, CancellationToken.None).ConfigureAwait(false);
			var done = stats.Sites.Values.Sum(c => c.Done);
			var failed = stats.Sites.Values.Sum(c => c.Failed);
			var rejected = stats.Sites.Values.Sum(c => c.Rejected);
			var items = Items(stats, mode);
			if (mode.Continued)
				LogContinuedSummary(_logger, stats.RunId, stats.Pipeline, stats.Status, elapsed, stats.Duration, done, failed, rejected, items, stats.Failures);
			else
				LogSummary(_logger, stats.RunId, stats.Pipeline, stats.Status, elapsed, done, failed, rejected, items, stats.Failures);
		}
		catch (Exception e)
		{
			LogSummaryFailed(_logger, e, runId);
		}
	}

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

	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Run {RunId} of {Pipeline}: {Status} in {Duration} ({Total} since it began); requests {Done} done, {Failed} failed, {Rejected} rejected; items: {Items}; failures {Failures}.")]
	private static partial void LogContinuedSummary(
		ILogger logger,
		Guid runId,
		string pipeline,
		RunStatus status,
		TimeSpan duration,
		TimeSpan total,
		int done,
		int failed,
		int rejected,
		string items,
		int failures);

	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Run {RunId} of {Pipeline}: {Elapsed}; {Sites}; {Rps:0.0} rps; items: {Items}; failures {Failures}.")]
	private static partial void LogProgress(
		ILogger logger,
		Guid runId,
		string pipeline,
		TimeSpan elapsed,
		string sites,
		double rps,
		string items,
		int failures);

	[LoggerMessage(Level = LogLevel.Warning, Message = "The summary of run {RunId} failed; the run itself is not affected.")]
	private static partial void LogSummaryFailed(ILogger logger, Exception exception, Guid runId);
}
