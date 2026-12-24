using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;

namespace Kumo.Fetching;

public class ExponentialRetryStrategy(SiteOptions site) : IRetryStrategy
{
	protected SiteOptions Site { get; } = site;

	public DateTimeOffset? NextAttempt(QueuedRequest request, ResponseVerdict verdict, DateTimeOffset now)
	{
		ArgumentNullException.ThrowIfNull(request);

		return verdict.Kind switch
		{
			ResponseVerdictKind.Retry => AfterRetry(request, verdict, now),
			ResponseVerdictKind.Blocked => AfterBlock(request, verdict, now),
			_ => throw new ArgumentException($"{verdict.Kind} is not retried.", nameof(verdict)),
		};
	}

	/// <summary>2 s · 2ⁿ⁻¹ up to <see cref="SiteOptions.RetryMaxDelay"/>, ±20%; <paramref name="retryAfter"/> wins.</summary>
	public static TimeSpan Backoff(SiteOptions site, int attempt, TimeSpan? retryAfter, double jitter)
	{
		ArgumentNullException.ThrowIfNull(site);
		ArgumentOutOfRangeException.ThrowIfLessThan(attempt, 1);

		if (retryAfter is { } after)
			return after;

		var exponential = site.RetryBaseDelay * Math.Pow(2, Math.Min(attempt - 1, 30));
		var capped = exponential < site.RetryMaxDelay ? exponential : site.RetryMaxDelay;

		return capped * (0.8 + 0.4 * Math.Clamp(jitter, 0, 1));
	}

	protected virtual DateTimeOffset? AfterRetry(QueuedRequest request, ResponseVerdict verdict, DateTimeOffset now)
	{
		ArgumentNullException.ThrowIfNull(request);

		return request.Attempts >= (verdict.MaxAttempts ?? Site.MaxAttempts) ? null : now + Backoff(Site, request.Attempts, verdict.RetryAfter, Jitter());
	}

	protected virtual DateTimeOffset? AfterBlock(QueuedRequest request, ResponseVerdict verdict, DateTimeOffset now)
	{
		ArgumentNullException.ThrowIfNull(request);

		var blocks = request.Blocks + 1;
		return blocks >= Site.MaxBlocked ? null : now + Backoff(Site, blocks, verdict.RetryAfter, Jitter());
	}

	protected virtual double Jitter() => Random.Shared.NextDouble();
}
