using Kumo.Abstractions.Failures;

namespace Kumo.Abstractions.Storage;

public sealed record FailureRecord(
	long Id,
	FailureKind Kind,
	FailureAction Action,
	string Stage,
	long? Seq,
	long? RequestId,
	string Error,
	DateTimeOffset At);
