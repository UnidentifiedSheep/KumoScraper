using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Storage;

namespace Kumo.Storage.EntityFramework.Entities;

internal sealed class FailureEntity
{
	public FailureEntity(Guid runId, NewFailure failure, DateTimeOffset at)
	{
		ArgumentNullException.ThrowIfNull(failure);
		ArgumentException.ThrowIfNullOrWhiteSpace(failure.Stage);

		RunId = runId;
		Kind = failure.Kind;
		Action = failure.Action;
		Stage = failure.Stage;
		Seq = failure.Seq;
		RequestId = failure.RequestId;
		Error = failure.Error;
		At = at.UtcTicks;
	}

	private FailureEntity()
	{
		Stage = null!;
		Error = null!;
	}

	public long Id { get; private set; }

	public Guid RunId { get; private set; }

	public FailureKind Kind { get; private set; }

	public FailureAction Action { get; private set; }

	public string Stage { get; private set; }

	public long? Seq { get; private set; }

	public long? RequestId { get; private set; }

	public string Error { get; private set; }

	public long At { get; private set; }

	public FailureRecord ToRecord() => new(Id, Kind, Action, Stage, Seq, RequestId, Error, Ticks.ToTime(At));
}
