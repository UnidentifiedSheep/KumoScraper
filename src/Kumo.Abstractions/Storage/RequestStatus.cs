namespace Kumo.Abstractions.Storage;

public enum RequestStatus
{
	Pending,
	Leased,
	Done,

	/// <summary>Permanently refused, e.g. a soft 404; not retried.</summary>
	Rejected,

	/// <summary>Gave up after retries.</summary>
	Failed,
}
