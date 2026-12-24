using System.Globalization;
using System.Text.RegularExpressions;
using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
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
	private const int ReasonsKept = 10;
	private const int ReasonsLogged = 5;

	private readonly ILogger _logger = logger ?? NullLogger<RunStatistics>.Instance;

	public async Task<RunStats> GetAsync(Guid runId, CancellationToken cancellationToken)
	{
		var run = await store.GetRunAsync(runId, cancellationToken).ConfigureAwait(false)
			?? throw new ArgumentException($"No run {runId}.", nameof(runId));
		var plan = pipelines.Get(run.Pipeline);

		var sites = new Dictionary<string, QueueCounts>(StringComparer.Ordinal);
		var byPageType = new Dictionary<string, IReadOnlyDictionary<string, QueueCounts>>(StringComparer.Ordinal);
		var reasons = new List<SiteReason>();
		foreach (var site in plan.Sites)
		{
			sites[site.Name] = await store.CountAsync(runId, site.Name, cancellationToken).ConfigureAwait(false);
			byPageType[site.Name] = ByDisplayName(await store.CountByPageTypeAsync(runId, site.Name, cancellationToken).ConfigureAwait(false));
			reasons.AddRange(Merge(site.Name, await store.CountReasonsAsync(runId, site.Name, 100, cancellationToken).ConfigureAwait(false)));
		}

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
		return new RunStats(run.Id, run.Pipeline, run.Status, duration, sites, steps, failures.Sum(f => f.Count))
		{
			ByPageType = byPageType,
			Reasons = [.. reasons.OrderByDescending(r => r.Count).Take(ReasonsKept)],
		};
	}

	/// <summary>Lines at Information while the run goes on; never throws. Returns requests done so far, for the next rate.</summary>
	/// <param name="live">What the running fetchers know, by site.</param>
	public async Task<int> LogProgressAsync(
		Guid runId,
		RunMode mode,
		TimeSpan elapsed,
		TimeSpan sinceLast,
		int doneBefore,
		IReadOnlyDictionary<string, SiteLive>? live = null)
	{
		if (!_logger.IsEnabled(LogLevel.Information))
			return doneBefore;

		try
		{
			var stats = await GetAsync(runId, CancellationToken.None).ConfigureAwait(false);
			var now = time.GetUtcNow();
			var done = stats.Sites.Values.Sum(c => c.Done + c.Rejected + c.Failed);
			var rps = sinceLast > TimeSpan.Zero ? (done - doneBefore) / sinceLast.TotalSeconds : 0;
			var sites = string.Join("; ", stats.Sites.Select(s => Site(s.Key, s.Value, live?.GetValueOrDefault(s.Key), now)));
			var left = Left(stats, rps);
			var items = Items(stats, mode);
			LogProgress(_logger, stats.RunId, stats.Pipeline, elapsed, sites, rps, left, items, stats.Failures);

			if (stats.ByPageType.Any(s => s.Value.Count > 1))
			{
				var byType = ByPageTypeLine(stats);
				LogByPageType(_logger, stats.RunId, stats.Pipeline, byType);
			}

			if (stats.Reasons.Count > 0)
			{
				var reasons = ReasonsLine(stats);
				LogReasons(_logger, stats.RunId, stats.Pipeline, reasons);
			}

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
			var reasons = stats.Reasons.Count > 0 ? $"; reasons: {ReasonsLine(stats)}" : "";
			if (mode.Continued)
				LogContinuedSummary(_logger, stats.RunId, stats.Pipeline, stats.Status, elapsed, stats.Duration, done, failed, rejected, items, stats.Failures, reasons);
			else
				LogSummary(_logger, stats.RunId, stats.Pipeline, stats.Status, elapsed, done, failed, rejected, items, stats.Failures, reasons);
		}
		catch (Exception e)
		{
			LogSummaryFailed(_logger, e, runId);
		}
	}

	/// <summary>The first line, without the proxy it went through or how many attempts it took, so alike reasons group.</summary>
	internal static string Normalize(string reason)
	{
		var line = reason.AsSpan();
		var end = line.IndexOfAny('\r', '\n');
		var first = Told().Replace((end < 0 ? line : line[..end]).Trim().ToString(), "");
		return first.Length <= 100 ? first : string.Concat(first.AsSpan(0, 99), "…");
	}

	private static string Site(string name, QueueCounts counts, SiteLive? live, DateTimeOffset now)
	{
		var parts = new List<string> { $"{name} {counts.Done} done", $"{counts.Ready} ready" };
		if (counts.Waiting > 0)
			parts.Add($"{counts.Waiting} waiting (next in {Span(counts.NextAttemptAt is { } next ? next - now : TimeSpan.Zero)})");

		parts.Add($"{counts.Leased} leased");
		parts.Add($"{counts.Failed} failed");
		if (counts.Rejected > 0)
			parts.Add($"{counts.Rejected} rejected");

		if (live?.Proxies is { } proxies)
			parts.Add($"proxies {proxies.Alive} alive {proxies.Resting} resting {proxies.Dead} dead" + (proxies.Checking > 0 ? $" {proxies.Checking} checking" : ""));

		if (live?.Latency is { Count: > 0 } latency)
			parts.Add(string.Join(", ", latency.Take(3).Select(h => $"{h.Host} {h.Average.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture)} ms")));

		return string.Join(", ", parts);
	}

	// A lower bound: what is queued now at the rate of the last interval, while navigators keep adding.
	private static string Left(RunStats stats, double rps)
	{
		var left = stats.Sites.Values.Sum(c => c.Pending + c.Leased);
		return rps > 0 && left > 0 ? $", at least {Span(TimeSpan.FromSeconds(left / rps))} left" : "";
	}

	private static string ByPageTypeLine(RunStats stats)
		=> string.Join("; ", stats.ByPageType.Where(s => s.Value.Count > 0).Select(s =>
			$"{s.Key}: " + string.Join(", ", s.Value.Select(t => $"{t.Key} {t.Value.Done} done {t.Value.Pending + t.Value.Leased} left"))));

	private static string ReasonsLine(RunStats stats)
	{
		var manySites = stats.Sites.Count > 1;
		return string.Join(", ", stats.Reasons.Take(ReasonsLogged).Select(r =>
			$"{(manySites ? $"{r.Site} " : "")}{Label(r.Status)} {r.Reason} ×{r.Count}"));
	}

	private static string Label(RequestStatus status)
		=> status switch
		{
			RequestStatus.Pending => "waiting",
			RequestStatus.Rejected => "rejected",
			_ => "failed",
		};

	private static string Span(TimeSpan span)
	{
		if (span <= TimeSpan.Zero)
			return "0s";

		return span.TotalHours >= 1 ? $"{(int)span.TotalHours}h {span.Minutes:00}m"
			: span.TotalMinutes >= 1 ? $"{span.Minutes}m {span.Seconds:00}s"
			: $"{Math.Max(1, (int)Math.Ceiling(span.TotalSeconds))}s";
	}

	private static IEnumerable<SiteReason> Merge(string site, IReadOnlyList<ReasonCount> counts)
		=> counts
			.GroupBy(c => (c.Status, Reason: Normalize(c.Reason)))
			.Select(g => new SiteReason(site, g.Key.Status, g.Key.Reason, g.Sum(c => c.Count)));

	// By class name where it is unique, so the line reads well; the registry name where two share one.
	private Dictionary<string, QueueCounts> ByDisplayName(IReadOnlyDictionary<string, QueueCounts> counts)
	{
		var named = counts
			.Where(c => c.Key.Length > 0)
			.Select(c => (Name: types.TryResolve(c.Key)?.Name ?? c.Key, Registry: c.Key, Counts: c.Value))
			.ToList();
		return named.ToDictionary(
			n => named.Count(o => o.Name == n.Name) > 1 ? n.Registry : n.Name,
			n => n.Counts,
			StringComparer.Ordinal);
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

	[GeneratedRegex(@"\s\((?:via [^)]*|gave up after \d+ attempts|blocked \d+ times)\)")]
	private static partial Regex Told();

	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Run {RunId} of {Pipeline}: {Status} in {Duration}; requests {Done} done, {Failed} failed, {Rejected} rejected; items: {Items}; failures {Failures}{Reasons}.")]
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
		int failures,
		string reasons);

	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Run {RunId} of {Pipeline}: {Status} in {Duration} ({Total} since it began); requests {Done} done, {Failed} failed, {Rejected} rejected; items: {Items}; failures {Failures}{Reasons}.")]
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
		int failures,
		string reasons);

	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Run {RunId} of {Pipeline}: {Elapsed}; {Sites}; {Rps:0.0} rps{Left}; items: {Items}; failures {Failures}.")]
	private static partial void LogProgress(
		ILogger logger,
		Guid runId,
		string pipeline,
		TimeSpan elapsed,
		string sites,
		double rps,
		string left,
		string items,
		int failures);

	[LoggerMessage(Level = LogLevel.Information, Message = "Run {RunId} of {Pipeline} by page type: {Types}.")]
	private static partial void LogByPageType(ILogger logger, Guid runId, string pipeline, string types);

	[LoggerMessage(Level = LogLevel.Information, Message = "Run {RunId} of {Pipeline} reasons: {Reasons}.")]
	private static partial void LogReasons(ILogger logger, Guid runId, string pipeline, string reasons);

	[LoggerMessage(Level = LogLevel.Warning, Message = "The summary of run {RunId} failed; the run itself is not affected.")]
	private static partial void LogSummaryFailed(ILogger logger, Exception exception, Guid runId);
}
