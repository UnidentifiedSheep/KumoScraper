using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kumo.Running;

/// <summary>Runs the pipelines of <c>RunOnStart</c> with the application, all at once; stopping the application cancels them.</summary>
internal sealed partial class KumoHostedService(
	RunOnStarts starts,
	IKumoRunner runner,
	IKumoStore store,
	TypeRegistry types,
	IHostApplicationLifetime lifetime,
	ILogger<KumoHostedService> logger,
	IConfiguration? configuration = null) : BackgroundService
{
	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		foreach (var start in starts.All)
			RunOnStartConfiguration.Apply(start, configuration, types);

		var succeeded = await Task.WhenAll(starts.All.Select(s => RunAsync(s, stoppingToken))).ConfigureAwait(false);
		if (stoppingToken.IsCancellationRequested || !starts.All.Any(s => s.StopApplicationWhenDone))
			return;

		if (succeeded.Contains(false))
			Environment.ExitCode = 1;

		lifetime.StopApplication();
	}

	private async Task<bool> RunAsync(RunOnStartOptions start, CancellationToken stoppingToken)
	{
		try
		{
			var run = start.Reprocesses
				? await ReprocessAsync(start, stoppingToken).ConfigureAwait(false)
				: start.ResumeUnfinished
					? await runner.RunOrResumeAsync(start.Pipeline, start.ToLaunch(), stoppingToken).ConfigureAwait(false)
					: await runner.RunAsync(start.Pipeline, start.ToLaunch(), stoppingToken).ConfigureAwait(false);

			LogFinished(logger, start.Pipeline, run.Id, run.Status);
			return true;
		}
		catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
		{
			LogStopped(logger, start.Pipeline);
			return true;
		}
		catch (Exception e)
		{
			LogFailed(logger, e, start.Pipeline);
			return false;
		}
	}

	private async Task<RunInfo> ReprocessAsync(RunOnStartOptions start, CancellationToken stoppingToken)
	{
		var runs = await store.ListRunsAsync(start.Pipeline, stoppingToken).ConfigureAwait(false);
		var latest = runs.Count > 0 ? runs[0] : throw new InvalidOperationException($"Pipeline '{start.Pipeline}' has no run to reprocess.");
		if (latest.Status != RunStatus.Completed)
			throw new InvalidOperationException($"The latest run {latest.Id} of '{start.Pipeline}' is {latest.Status}; reprocessing is for a completed run.");

		return await runner.ReprocessAsync(latest.Id, start.ReprocessFrom, stoppingToken).ConfigureAwait(false);
	}

	[LoggerMessage(Level = LogLevel.Information, Message = "Pipeline {Pipeline}: run {RunId} is {Status}.")]
	private static partial void LogFinished(ILogger logger, string pipeline, Guid runId, RunStatus status);

	[LoggerMessage(Level = LogLevel.Information, Message = "Pipeline {Pipeline} is stopped with the application; it resumes on the next start.")]
	private static partial void LogStopped(ILogger logger, string pipeline);

	[LoggerMessage(Level = LogLevel.Error, Message = "Pipeline {Pipeline} failed.")]
	private static partial void LogFailed(ILogger logger, Exception exception, string pipeline);
}
