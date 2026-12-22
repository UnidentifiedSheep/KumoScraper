namespace Kumo.Abstractions.Http;

public enum ResponseVerdictKind
{
	Accept,

	Retry,

	/// <summary>Retry and pause the host; does not use up an attempt.</summary>
	Blocked,

	/// <summary>Permanent and expected (soft 404): not retried, not stored.</summary>
	Reject,

	/// <summary>Permanent error (e.g. 403): the request is marked failed.</summary>
	Fail,
}
