namespace Kumo.Abstractions.Http;

public enum ResponseVerdictKind
{
	Accept,

	/// <summary>Transient: retry later.</summary>
	Retry,

	/// <summary>Retry, and tell the limiter and proxies to slow down or switch. Does not use up an attempt.</summary>
	Blocked,

	/// <summary>Permanent and expected, e.g. a soft 404: do not retry, do not store the page.</summary>
	Reject,

	/// <summary>Permanent error, e.g. 403: do not retry; the request is marked failed.</summary>
	Fail,
}
