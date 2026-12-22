using Kumo.Abstractions.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kumo.Running;

/// <summary>Runs the pipelines of <c>RunOnStart</c> with the application; stopping the application cancels them.</summary>
internal sealed partial class KumoHostedService(
	IReadOnlyList<RunOnStartOptions> starts,
	IKumoRunner runner,
	IKumoStore store,
	IHostApplicationLifetime lifetime,
	ILogger<KumoHostedService> logger) : BackgroundService
{
	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		var succeeded = await Task.WhenAll(starts.Select(s => RunAsync(s, stoppingToken))).ConfigureAwait(false);
		if (stoppingToken.IsCancellationRequested || !starts.Any(s => s.StopApplicationWhenDone))
			return;

		if (succeeded.Contains(false))
			Environment.ExitCode = 1;

		lifetime.StopApplication();
	}

	private async Task<bool> RunAsync(RunOnStartOptions start, CancellationToken stoppingToken)
	{
		try
		{
			var unfinished = start.ResumeUnfinished ? await FindUnfinishedAsync(start.Pipeline, stoppingToken).ConfigureAwait(false) : null;
			var run = unfinished is null
				? await runner.RunAsync(start.Pipeline, stoppingToken).ConfigureAwait(false)
				: await runner.ResumeAsync(unfinished.Id, new ResumeOptions { ReleaseLeases = start.ReleaseLeases }, stoppingToken)
					.ConfigureAwait(false);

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

	private async Task<RunInfo?> FindUnfinishedAsync(string pipeline, CancellationToken cancellationToken)
	{
		var runs = await store.ListRunsAsync(pipeline, cancellationToken).ConfigureAwait(false);
		return runs.Count > 0 && runs[0].Status != RunStatus.Completed ? runs[0] : null;
	}

	[LoggerMessage(Level = LogLevel.Information, Message = "Pipeline {Pipeline}: run {RunId} is {Status}.")]
	private static partial void LogFinished(ILogger logger, string pipeline, Guid runId, RunStatus status);

	[LoggerMessage(Level = LogLevel.Information, Message = "Pipeline {Pipeline} is stopped with the application; it resumes on the next start.")]
	private static partial void LogStopped(ILogger logger, string pipeline);

	[LoggerMessage(Level = LogLevel.Error, Message = "Pipeline {Pipeline} failed.")]
	private static partial void LogFailed(ILogger logger, Exception exception, string pipeline);
}
