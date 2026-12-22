namespace Kumo.Abstractions.Storage;

public sealed record RunInfo(
	Guid Id,
	string Pipeline,
	RunStatus Status,
	DateTimeOffset StartedAt,
	DateTimeOffset? FinishedAt,
	bool Pinned);
