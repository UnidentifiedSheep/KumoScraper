namespace Kumo.Abstractions.Http;

public readonly record struct ResponseVerdict(ResponseVerdictKind Kind, string? Reason = null, TimeSpan? RetryAfter = null)
{
	public static ResponseVerdict Accept => new(ResponseVerdictKind.Accept);

	public static ResponseVerdict Retry(string reason, TimeSpan? after = null) => new(ResponseVerdictKind.Retry, reason, after);

	public static ResponseVerdict Blocked(string reason) => new(ResponseVerdictKind.Blocked, reason);

	public static ResponseVerdict Reject(string reason) => new(ResponseVerdictKind.Reject, reason);

	public static ResponseVerdict Fail(string reason) => new(ResponseVerdictKind.Fail, reason);
}
