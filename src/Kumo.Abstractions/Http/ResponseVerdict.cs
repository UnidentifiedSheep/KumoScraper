namespace Kumo.Abstractions.Http;

public readonly record struct ResponseVerdict(ResponseVerdictKind Kind, string? Reason = null, TimeSpan? RetryAfter = null)
{
	/// <summary>A retry gives up after this many attempts in all instead of the site's <c>MaxAttempts</c>, e.g. <c>Retry("country restriction") with { MaxAttempts = 2 }</c>.</summary>
	public int? MaxAttempts
	{
		get;
		init
		{
			if (value is { } max)
				ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);

			field = value;
		}
	}

	public static ResponseVerdict Accept => new(ResponseVerdictKind.Accept);

	public static ResponseVerdict Retry(string reason, TimeSpan? after = null) => new(ResponseVerdictKind.Retry, reason, after);

	public static ResponseVerdict Blocked(string reason) => new(ResponseVerdictKind.Blocked, reason);

	public static ResponseVerdict Reject(string reason) => new(ResponseVerdictKind.Reject, reason);

	public static ResponseVerdict Fail(string reason) => new(ResponseVerdictKind.Fail, reason);
}
