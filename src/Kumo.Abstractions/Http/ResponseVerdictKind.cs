namespace Kumo.Abstractions.Http;

public enum ResponseVerdictKind
{
	Accept,

	/// <summary>Transient: retry later.</summary>
	Retry,

	/// <summary>Retry, and tell the limiter and proxies to slow down or switch.</summary>
	Blocked,

	/// <summary>Permanent: do not retry, do not store the page.</summary>
	Reject,
}
