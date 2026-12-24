using Kumo.Abstractions.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kumo.Running;

/// <summary>Runs the pipelines of <c>RunOnStart</c> with the application, all at once; stopping the application cancels them.</summary>
internal sealed partial class KumoHostedService(
	RunOnStarts starts,
	IKumoRunner runner,
	IHostApplicationLifetime lifetime,
	ILogger<KumoHostedService> logger) : BackgroundService
{
	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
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
			var run = start.ResumeUnfinished
				? await runner.RunOrResumeAsync(start.Pipeline, new ResumeOptions { ReleaseLeases = start.ReleaseLeases }, stoppingToken).ConfigureAwait(false)
				: await runner.RunAsync(start.Pipeline, stoppingToken).ConfigureAwait(false);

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

	[LoggerMessage(Level = LogLevel.Information, Message = "Pipeline {Pipeline}: run {RunId} is {Status}.")]
	private static partial void LogFinished(ILogger logger, string pipeline, Guid runId, RunStatus status);

	[LoggerMessage(Level = LogLevel.Information, Message = "Pipeline {Pipeline} is stopped with the application; it resumes on the next start.")]
	private static partial void LogStopped(ILogger logger, string pipeline);

	[LoggerMessage(Level = LogLevel.Error, Message = "Pipeline {Pipeline} failed.")]
	private static partial void LogFailed(ILogger logger, Exception exception, string pipeline);
}
