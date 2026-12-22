namespace Kumo.Abstractions.Storage;

/// <param name="Incompatible">Failed because its stored records no longer match the types; resuming would fail the same way.</param>
public sealed record RunInfo(
	Guid Id,
	string Pipeline,
	RunStatus Status,
	DateTimeOffset StartedAt,
	DateTimeOffset? FinishedAt,
	bool Pinned,
	bool Incompatible = false);
