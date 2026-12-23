using Kumo.Abstractions.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kumo.Running;

/// <summary>Deletes the runs that retention no longer keeps, once per interval per pipeline, across restarts.</summary>
internal sealed partial class KumoRetentionService(
	KumoPipelines pipelines,
	IKumoRunner runner,
	IKumoStore store,
	KumoOptions options,
	TimeProvider time,
	ILogger<KumoRetentionService> logger) : BackgroundService
{
	private static readonly TimeSpan MaxWake = TimeSpan.FromHours(1);

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		var kept = pipelines.All.Where(p => p.Retention.IsSet).Select(p => p.Name).ToList();
		if (kept.Count == 0)
			return;

		var wake = options.RetentionInterval < MaxWake ? options.RetentionInterval : MaxWake;
		while (true)
		{
			foreach (var pipeline in kept)
				await CleanupIfDueAsync(pipeline, stoppingToken).ConfigureAwait(false);

			await Task.Delay(wake, time, stoppingToken).ConfigureAwait(false);
		}
	}

	private async Task CleanupIfDueAsync(string pipeline, CancellationToken stoppingToken)
	{
		try
		{
			var now = time.GetUtcNow();
			var last = await store.GetRetentionCheckAsync(pipeline, stoppingToken).ConfigureAwait(false);
			if (last is not null && now - last < options.RetentionInterval)
				return;

			var deleted = await runner.CleanupAsync(pipeline, stoppingToken).ConfigureAwait(false);
			await store.SetRetentionCheckAsync(pipeline, now, stoppingToken).ConfigureAwait(false);
			LogCleaned(logger, pipeline, deleted);
		}
		catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
		{
			LogFailed(logger, e, pipeline);
		}
	}

	[LoggerMessage(Level = LogLevel.Information, Message = "Retention of pipeline {Pipeline} deleted {Deleted} runs.")]
	private static partial void LogCleaned(ILogger logger, string pipeline, int deleted);

	[LoggerMessage(Level = LogLevel.Warning, Message = "Retention of pipeline {Pipeline} failed; it is tried again later.")]
	private static partial void LogFailed(ILogger logger, Exception exception, string pipeline);
}
