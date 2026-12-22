using Kumo.Abstractions.Storage;

namespace Kumo.Abstractions.Failures;

/// <param name="Stage">The step or site name.</param>
/// <param name="Attempt">Failures in a row of this entry, request or read, from 1.</param>
/// <param name="Items">Entries in the failed write: a sink writes batches, <paramref name="Entry"/> is the first.</param>
public sealed record KumoFailure(
	FailureKind Kind,
	StageRole Role,
	Guid RunId,
	string Pipeline,
	string Stage,
	Exception Exception,
	int Attempt,
	JournalEntry? Entry = null,
	QueuedRequest? Request = null,
	int Items = 1);
