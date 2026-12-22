namespace Kumo.Abstractions.Storage;

public enum RequestStatus
{
	Pending,
	Leased,
	Done,

	Rejected,

	Failed,
}
