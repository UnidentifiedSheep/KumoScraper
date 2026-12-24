using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Storage;
using Kumo.Fetching.Verdicts;
using Microsoft.Extensions.Logging;

namespace Kumo.Failures;

/// <summary>Asks the handler, logs the decision and, on stop, records it and signals the runner.</summary>
internal sealed partial class FailurePolicy(IKumoExceptionHandler handler, IKumoStore store, string pipeline, ILogger logger)
{
	private const int MaxError = 8000;

	// The longest wait a timer takes; a longer one would crash the loop that waits.
	private static readonly TimeSpan MaxDelay = TimeSpan.FromDays(49);

	private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private int _stopping;

	/// <summary>Faults with the exception that stopped the run.</summary>
	public Task Stopped => _stopped.Task;

	public static string Describe(Exception exception)
	{
		var text = exception.ToString();
		return text.Length <= MaxError ? text : text[..MaxError];
	}

	public async Task<FailureDecision> DecideAsync(
		FailureKind kind,
		StageRole role,
		string stage,
		Guid runId,
		Exception exception,
		int attempt,
		JournalEntry? entry = null,
		QueuedRequest? request = null,
		int items = 1)
	{
		var failure = new KumoFailure(kind, role, runId, pipeline, stage, exception, attempt, entry, request, items);
		FailureDecision decision;
		try
		{
			decision = await handler.HandleAsync(failure, CancellationToken.None).ConfigureAwait(false);
		}
		catch (Exception e)
		{
			LogHandlerFailed(logger, e, kind, stage);
			decision = FailureDecision.Stop;
		}

		if (decision.Action == FailureAction.Retry && decision.Delay > MaxDelay)
			decision = FailureDecision.Retry(MaxDelay);

		// The run stops once: workers that hit the same wall after the first are not news.
		if (decision.Action == FailureAction.Stop && Interlocked.Exchange(ref _stopping, 1) == 1)
		{
			LogStopAgain(logger, failure.Exception, failure.Kind, failure.Stage);
			return decision;
		}

		Log(failure, decision);
		if (decision.Action == FailureAction.Stop)
			await StopAsync(failure).ConfigureAwait(false);

		return decision;
	}

	private async Task StopAsync(KumoFailure failure)
	{
		try
		{
			var record = new NewFailure(failure.Kind, FailureAction.Stop, failure.Stage, Describe(failure.Exception), failure.Entry?.Seq, failure.Request?.Id);
			await store.RunAsync(failure.RunId, tx => tx.RecordFailureAsync(record, CancellationToken.None), CancellationToken.None)
				.ConfigureAwait(false);
		}
		catch (Exception e)
		{
			LogRecordFailed(logger, e, failure.Stage);
		}

		_stopped.TrySetException(failure.Exception);
	}

	private void Log(KumoFailure failure, FailureDecision decision)
	{
		var at = failure.Entry is { } entry ? $"entry {entry.Seq}" : failure.Request is { } request ? $"request {request.Id} ({request.Request.Url})" : "read";
		switch (decision.Action)
		{
			case FailureAction.Retry:
				LogRetry(logger, failure.Exception, failure.Kind, failure.Stage, at, failure.Attempt, decision.Delay);
				break;
			case FailureAction.Skip:
				LogSkip(logger, failure.Exception, failure.Kind, failure.Stage, at, failure.Attempt);
				break;
			default:
				LogStop(logger, failure.Exception, failure.Kind, failure.Stage, at, failure.Attempt);
				break;
		}
	}

	[LoggerMessage(Level = LogLevel.Warning, Message = "{Kind} failure in {Stage} at {At}, attempt {Attempt}; retrying in {Delay}.")]
	private static partial void LogRetry(ILogger logger, Exception exception, FailureKind kind, string stage, string at, int attempt, TimeSpan delay);

	[LoggerMessage(Level = LogLevel.Error, Message = "{Kind} failure in {Stage} at {At}, attempt {Attempt}; skipped.")]
	private static partial void LogSkip(ILogger logger, Exception exception, FailureKind kind, string stage, string at, int attempt);

	[LoggerMessage(Level = LogLevel.Critical, Message = "{Kind} failure in {Stage} at {At}, attempt {Attempt}; the run stops.")]
	private static partial void LogStop(ILogger logger, Exception exception, FailureKind kind, string stage, string at, int attempt);

	[LoggerMessage(Level = LogLevel.Debug, Message = "{Kind} failure in {Stage} while the run is already stopping.")]
	private static partial void LogStopAgain(ILogger logger, Exception exception, FailureKind kind, string stage);

	[LoggerMessage(Level = LogLevel.Critical, Message = "The exception handler failed on a {Kind} failure in {Stage}; the run stops.")]
	private static partial void LogHandlerFailed(ILogger logger, Exception exception, FailureKind kind, string stage);

	[LoggerMessage(Level = LogLevel.Error, Message = "The failure that stops the run could not be recorded for {Stage}.")]
	private static partial void LogRecordFailed(ILogger logger, Exception exception, string stage);
}
