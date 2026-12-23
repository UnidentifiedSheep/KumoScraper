using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Serialization;

namespace Kumo.Failures;

/// <summary>Skips bad pages, retries sinks and storage and stops when they keep failing.</summary>
public sealed class DefaultKumoExceptionHandler(DefaultKumoExceptionHandlerOptions? options = null) : IKumoExceptionHandler
{
	private readonly DefaultKumoExceptionHandlerOptions _options = options ?? new DefaultKumoExceptionHandlerOptions();

	public ValueTask<FailureDecision> HandleAsync(KumoFailure failure, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(failure);

		return ValueTask.FromResult(Decide(failure));
	}

	private FailureDecision Decide(KumoFailure failure)
		=> failure.Kind switch
		{
			// Skipping would skip every record of the changed type; after the fix the run resumes in place.
			_ when failure.Exception is JournalFormatException => FailureDecision.Stop,
			// Every request would fail the same way until the proxies are fixed.
			_ when failure.Exception is NoLiveProxyException => FailureDecision.Stop,
			// The body was never stored, so no retry brings it back; the direct sink already has the page.
			_ when failure.Exception is BodyNotStoredException => FailureDecision.Skip,
			// Losing an item silently is worse than stopping a run that can be resumed.
			FailureKind.Entry when failure.Role == StageRole.Sink => failure.Attempt <= _options.SinkRetries
				? FailureDecision.Retry(Backoff(_options.SinkFirstDelay, failure.Attempt, TimeSpan.MaxValue))
				: FailureDecision.Stop,
			FailureKind.Entry => FailureDecision.Skip,
			FailureKind.Request => failure.Attempt <= _options.RequestRetries
				? FailureDecision.Retry(Backoff(_options.RequestFirstDelay, failure.Attempt, _options.RequestMaxDelay))
				: FailureDecision.Skip,
			_ => failure.Attempt <= _options.ReadRetries
				? FailureDecision.Retry(Backoff(_options.ReadFirstDelay, failure.Attempt, _options.ReadMaxDelay))
				: FailureDecision.Stop,
		};

	// In ticks as a double, so a long first delay cannot overflow TimeSpan.
	private static TimeSpan Backoff(TimeSpan first, int attempt, TimeSpan max)
	{
		var ticks = first.Ticks * Math.Pow(2, Math.Min(attempt - 1, 30));
		return ticks < max.Ticks ? TimeSpan.FromTicks((long)ticks) : max;
	}
}
