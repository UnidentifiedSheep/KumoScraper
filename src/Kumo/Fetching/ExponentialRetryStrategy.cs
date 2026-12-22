using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;

namespace Kumo.Fetching;

/// <summary>
/// Exponential backoff with ±20% jitter; the site's <c>Retry-After</c> wins. Gives up after
/// <see cref="SiteOptions.MaxAttempts"/> retries or <see cref="SiteOptions.MaxBlocked"/> blocks.
/// </summary>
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

	/// <summary>2 s · 2ⁿ⁻¹ capped by <see cref="SiteOptions.RetryMaxDelay"/>, ±20%; <paramref name="retryAfter"/> wins.</summary>
	public static TimeSpan Backoff(SiteOptions site, int attempt, TimeSpan? retryAfter, double jitter)
	{
		ArgumentNullException.ThrowIfNull(site);
		ArgumentOutOfRangeException.ThrowIfLessThan(attempt, 1);

		if (retryAfter is { } after)
			return after;

		var exponential = site.RetryBaseDelay * Math.Pow(2, Math.Min(attempt - 1, 30));
		var capped = exponential < site.RetryMaxDelay ? exponential : site.RetryMaxDelay;

		// ±20% so that requests failed together do not come back together.
		return capped * (0.8 + 0.4 * Math.Clamp(jitter, 0, 1));
	}

	protected virtual DateTimeOffset? AfterRetry(QueuedRequest request, ResponseVerdict verdict, DateTimeOffset now)
	{
		ArgumentNullException.ThrowIfNull(request);

		return request.Attempts >= Site.MaxAttempts ? null : now + Backoff(Site, request.Attempts, verdict.RetryAfter, Jitter());
	}

	/// <summary>Blocks are counted on their own, so being rate-limited does not use up attempts.</summary>
	protected virtual DateTimeOffset? AfterBlock(QueuedRequest request, ResponseVerdict verdict, DateTimeOffset now)
	{
		ArgumentNullException.ThrowIfNull(request);

		var blocks = request.Blocks + 1;
		return blocks >= Site.MaxBlocked ? null : now + Backoff(Site, blocks, verdict.RetryAfter, Jitter());
	}

	protected virtual double Jitter() => Random.Shared.NextDouble();
}
