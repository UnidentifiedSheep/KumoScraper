namespace Kumo.Abstractions.Storage;

/// <param name="Incompatible">Failed because its stored records no longer match the types; resuming would fail the same way.</param>
/// <param name="Definition">The pipeline as it was when the run last started, to check a resume against; null for older runs.</param>
public sealed record RunInfo(
	Guid Id,
	string Pipeline,
	RunStatus Status,
	DateTimeOffset StartedAt,
	DateTimeOffset? FinishedAt,
	bool Pinned,
	bool Incompatible = false,
	string? Definition = null);
