using Kumo.Abstractions.Http;

namespace Kumo.Abstractions.Storage;

public sealed record QueuedRequest(
	long Id,
	string Site,
	Request Request,
	string Fingerprint,
	RequestStatus Status,
	int Attempts,
	int Blocks,
	int Errors,
	DateTimeOffset NextAttemptAt,
	DateTimeOffset? LeasedUntil,
	EntryRef? Parent,
	string? LastError,
	int Depth = 0);
