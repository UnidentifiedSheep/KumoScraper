using System.Globalization;
using System.Text;
using System.Text.Json;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Running;
using Kumo.Storage.EntityFramework;
using Microsoft.EntityFrameworkCore;

namespace Kumo.Cli;

/// <summary>A failure to tell the user plainly, without a stack.</summary>
internal sealed class InspectionException(string message) : Exception(message);

/// <summary>The commands; reads rows as they are stored, so it needs none of the pipeline's types.</summary>
internal sealed class Inspection(KumoDbContext context, TextWriter output)
{
	public async Task<int> RunsAsync(string? pipeline, int limit, CancellationToken cancellationToken)
	{
		var runs = await context.Runs
			.AsNoTracking()
			.Where(r => pipeline == null || r.Pipeline == pipeline)
			.OrderByDescending(r => r.StartedAt)
			.Take(limit)
			.ToListAsync(cancellationToken)
			.ConfigureAwait(false);

		await output.WriteLineAsync($"{"RUN",-36}  {"PIPELINE",-20}  {"STATUS",-10}  {"STARTED",-19}  {"FINISHED",-19}  FLAGS").ConfigureAwait(false);
		foreach (var run in runs)
		{
			var flags = string.Join(" ", new[] { run.Pinned ? "pinned" : null, run.Incompatible ? "incompatible" : null }.OfType<string>());
			await output.WriteLineAsync(
					$"{run.Id,-36}  {run.Pipeline,-20}  {run.Status,-10}  {Time(run.StartedAt),-19}  {Time(run.FinishedAt),-19}  {flags}")
				.ConfigureAwait(false);
		}

		return 0;
	}

	public async Task<int> StatsAsync(string run, CancellationToken cancellationToken)
	{
		var found = await RunAsync(run, cancellationToken).ConfigureAwait(false);
		var id = found.Id;
		var finished = found.FinishedAt is { } end ? Ticks.ToTime(end) : DateTimeOffset.UtcNow;
		var took = finished - Ticks.ToTime(found.StartedAt);
		await output.WriteLineAsync($"Run {id} of {found.Pipeline}: {found.Status}, started {Time(found.StartedAt)}, took {(int)took.TotalHours}:{took:mm\\:ss}").ConfigureAwait(false);

		var counts = await context.Requests.AsNoTracking()
			.Where(r => r.RunId == id)
			.GroupBy(r => new { r.Site, r.PageType, r.Status })
			.Select(g => new { g.Key.Site, g.Key.PageType, g.Key.Status, Count = g.Count() })
			.ToListAsync(cancellationToken)
			.ConfigureAwait(false);
		var errors = await context.Requests.AsNoTracking()
			.Where(r => r.RunId == id && r.LastError != null && r.Status != RequestStatus.Done)
			.GroupBy(r => new { r.Site, r.Status, r.LastError })
			.Select(g => new { g.Key.Site, g.Key.Status, g.Key.LastError, Count = g.Count() })
			.ToListAsync(cancellationToken)
			.ConfigureAwait(false);

		foreach (var site in counts.GroupBy(c => c.Site).OrderBy(s => s.Key, StringComparer.Ordinal))
		{
			int Of(RequestStatus status) => site.Where(c => c.Status == status).Sum(c => c.Count);

			await output.WriteLineAsync(
					$"Site {site.Key}: {Of(RequestStatus.Done)} done, {Of(RequestStatus.Pending)} pending, {Of(RequestStatus.Leased)} leased, {Of(RequestStatus.Failed)} failed, {Of(RequestStatus.Rejected)} rejected")
				.ConfigureAwait(false);
			foreach (var type in site.GroupBy(c => c.PageType).OrderBy(t => t.Key, StringComparer.Ordinal))
			{
				var done = type.Where(c => c.Status == RequestStatus.Done).Sum(c => c.Count);
				var left = type.Where(c => c.Status is RequestStatus.Pending or RequestStatus.Leased).Sum(c => c.Count);
				await output.WriteLineAsync($"  {ShortName(type.Key),-30} {done,8} done {left,8} left").ConfigureAwait(false);
			}

			var reasons = errors.Where(e => e.Site == site.Key)
				.GroupBy(e => (e.Status, Reason: RunStatistics.Normalize(e.LastError!)))
				.Select(g => (g.Key.Status, g.Key.Reason, Count: g.Sum(e => e.Count)))
				.OrderByDescending(r => r.Count)
				.Take(10);
			foreach (var (status, reason, count) in reasons)
				await output.WriteLineAsync($"  {Label(status),-8} {count,8}  {reason}").ConfigureAwait(false);
		}

		var journals = await context.StageItems.AsNoTracking()
			.Where(i => i.RunId == id)
			.GroupBy(i => i.Stage)
			.Select(g => new { Stage = g.Key, Count = g.Count() })
			.OrderBy(g => g.Stage)
			.ToListAsync(cancellationToken)
			.ConfigureAwait(false);
		await output.WriteLineAsync("Journals:").ConfigureAwait(false);
		foreach (var journal in journals)
			await output.WriteLineAsync($"  {journal.Stage,-40} {journal.Count,8}").ConfigureAwait(false);

		var failures = await context.Failures.AsNoTracking()
			.Where(f => f.RunId == id)
			.GroupBy(f => new { f.Kind, f.Action, f.Stage })
			.Select(g => new { g.Key.Kind, g.Key.Action, g.Key.Stage, Count = g.Count() })
			.ToListAsync(cancellationToken)
			.ConfigureAwait(false);
		await output.WriteLineAsync($"Failures: {failures.Sum(f => f.Count)}").ConfigureAwait(false);
		foreach (var failure in failures.OrderByDescending(f => f.Count))
			await output.WriteLineAsync($"  {failure.Kind} {failure.Action} {failure.Stage} ×{failure.Count}").ConfigureAwait(false);

		return 0;
	}

	public async Task<int> RequestsAsync(string run, RequestStatus? status, string? site, int limit, CancellationToken cancellationToken)
	{
		var id = (await RunAsync(run, cancellationToken).ConfigureAwait(false)).Id;
		var requests = await context.Requests.AsNoTracking()
			.Where(r => r.RunId == id && (status == null || r.Status == status) && (site == null || r.Site == site))
			.OrderBy(r => r.Id)
			.Take(limit)
			.ToListAsync(cancellationToken)
			.ConfigureAwait(false);

		foreach (var request in requests)
		{
			var reason = request.LastError is { } error ? $"  {RunStatistics.Normalize(error)}" : "";
			await output.WriteLineAsync($"{request.Id,8}  {request.Site,-12} {request.Status,-8} {request.Attempts,2}  {UrlOf(request.Request)}{reason}").ConfigureAwait(false);
		}

		return 0;
	}

	public async Task<int> FailuresAsync(string run, int limit, CancellationToken cancellationToken)
	{
		var id = (await RunAsync(run, cancellationToken).ConfigureAwait(false)).Id;
		var failures = await context.Failures.AsNoTracking()
			.Where(f => f.RunId == id)
			.OrderBy(f => f.Id)
			.Take(limit)
			.ToListAsync(cancellationToken)
			.ConfigureAwait(false);

		foreach (var failure in failures)
		{
			var at = failure.Seq is { } seq ? $"entry {seq}" : failure.RequestId is { } request ? $"request {request}" : "-";
			await output.WriteLineAsync($"{Time(failure.At),-19}  {failure.Kind,-7} {failure.Action,-4} {failure.Stage,-24} {at,-16} {RunStatistics.Normalize(failure.Error)}")
				.ConfigureAwait(false);
		}

		return 0;
	}

	/// <param name="export">A directory for the bodies, one file each, and <c>index.jsonl</c> with the rest.</param>
	public async Task<int> PagesAsync(string run, string? stage, int limit, string? export, CancellationToken cancellationToken)
	{
		var id = (await RunAsync(run, cancellationToken).ConfigureAwait(false)).Id;

		// Page journals are named site:PageType (kept rejected answers end in #rejected); step journals are not.
		var entries = await context.StageItems.AsNoTracking()
			.Where(i => i.RunId == id && (stage == null ? i.Stage.Contains(':') : i.Stage == stage))
			.OrderBy(i => i.Stage)
			.ThenBy(i => i.Seq)
			.Take(limit)
			.ToListAsync(cancellationToken)
			.ConfigureAwait(false);

		using var index = export is null ? null : OpenIndex(export);
		foreach (var entry in entries)
		{
			var record = JsonSerializer.Deserialize<PageRecord>(entry.Payload, JsonSerializerOptions.Web)
				?? throw new InspectionException($"Entry {entry.Seq} of {entry.Stage} is not a page.");
			var body = record.RawKey is { } key ? await BodyAsync(key, cancellationToken).ConfigureAwait(false) : null;
			await output.WriteLineAsync($"{entry.Stage,-32} {entry.Seq,6}  {record.StatusCode}  {Size(body),9}  {record.Url}").ConfigureAwait(false);

			if (export is null)
				continue;

			var file = body is null ? null : Path.Combine(Safe(entry.Stage), $"{entry.Seq:D6}.{Extension(record.Headers)}");
			if (file is not null && body is not null)
			{
				Directory.CreateDirectory(Path.Combine(export, Safe(entry.Stage)));
				await File.WriteAllBytesAsync(Path.Combine(export, file), body, cancellationToken).ConfigureAwait(false);
			}

			var line = JsonSerializer.Serialize(
				new { stage = entry.Stage, seq = entry.Seq, url = record.Url, status = record.StatusCode, headers = record.Headers, fetchedAt = record.FetchedAt, proxy = record.Proxy, reason = record.Reason, file },
				JsonSerializerOptions.Web);
			await index!.WriteLineAsync(line).ConfigureAwait(false);
		}

		return 0;
	}

	public async Task<int> ItemsAsync(string run, string stage, int limit, CancellationToken cancellationToken)
	{
		var id = (await RunAsync(run, cancellationToken).ConfigureAwait(false)).Id;
		var entries = await context.StageItems.AsNoTracking()
			.Where(i => i.RunId == id && i.Stage == stage)
			.OrderBy(i => i.Seq)
			.Take(limit)
			.ToListAsync(cancellationToken)
			.ConfigureAwait(false);

		foreach (var entry in entries)
			await output.WriteLineAsync($"{entry.Seq,6}  {Encoding.UTF8.GetString(entry.Payload)}").ConfigureAwait(false);

		return 0;
	}

	// By id or by its first characters, as the runs command shows them.
	private async Task<Storage.EntityFramework.Entities.RunEntity> RunAsync(string run, CancellationToken cancellationToken)
	{
		var runs = await context.Runs.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
		var matches = runs.Where(r => r.Id.ToString().StartsWith(run, StringComparison.OrdinalIgnoreCase)
			|| r.Id.ToString("N").StartsWith(run, StringComparison.OrdinalIgnoreCase)).ToList();
		return matches.Count switch
		{
			1 => matches[0],
			0 => throw new InspectionException($"No run '{run}'."),
			_ => throw new InspectionException($"'{run}' starts {matches.Count} runs; give more of the id."),
		};
	}

	private async Task<byte[]?> BodyAsync(string key, CancellationToken cancellationToken)
		=> (await context.RawBodies.AsNoTracking().FirstOrDefaultAsync(b => b.Key == key, cancellationToken).ConfigureAwait(false))?.Decompress();

	private static StreamWriter OpenIndex(string export)
	{
		Directory.CreateDirectory(export);
		return new StreamWriter(Path.Combine(export, "index.jsonl"), append: false, new UTF8Encoding(false));
	}

	private static string UrlOf(byte[] request)
	{
		using var json = JsonDocument.Parse(request);
		return json.RootElement.TryGetProperty("url", out var url) ? url.GetString() ?? "" : "";
	}

	private static string Extension(IReadOnlyDictionary<string, string> headers)
	{
		var type = headers.FirstOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value ?? "";
		return type switch
		{
			_ when type.Contains("html", StringComparison.OrdinalIgnoreCase) => "html",
			_ when type.Contains("json", StringComparison.OrdinalIgnoreCase) => "json",
			_ when type.Contains("xml", StringComparison.OrdinalIgnoreCase) => "xml",
			_ when type.Contains("jpeg", StringComparison.OrdinalIgnoreCase) => "jpg",
			_ when type.Contains("png", StringComparison.OrdinalIgnoreCase) => "png",
			_ when type.Contains("gif", StringComparison.OrdinalIgnoreCase) => "gif",
			_ when type.Contains("webp", StringComparison.OrdinalIgnoreCase) => "webp",
			_ when type.Contains("pdf", StringComparison.OrdinalIgnoreCase) => "pdf",
			_ when type.StartsWith("text/", StringComparison.OrdinalIgnoreCase) => "txt",
			_ => "bin",
		};
	}

	private static string Safe(string stage) => string.Concat(stage.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_'));

	private static string ShortName(string pageType) => pageType.Length == 0 ? "(before page types were kept)" : pageType[(pageType.LastIndexOfAny(['.', '+']) + 1)..];

	private static string Label(RequestStatus status) => status == RequestStatus.Pending ? "waiting" : status.ToString().ToLowerInvariant();

	private static string Size(byte[]? body) => body is null ? "no body" : $"{body.Length} B";

	private static string Time(long? ticks) => ticks is { } value ? Ticks.ToTime(value).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "";
}
