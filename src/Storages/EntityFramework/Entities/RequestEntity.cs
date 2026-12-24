using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;

namespace Kumo.Storage.EntityFramework.Entities;

internal sealed class RequestEntity
{
	public RequestEntity(
		Guid runId,
		string site,
		byte[] request,
		string fingerprint,
		int priority,
		DateTimeOffset now,
		EntryRef? parent,
		int depth,
		string pageType)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(site);
		ArgumentNullException.ThrowIfNull(request);
		ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);

		RunId = runId;
		Site = site;
		Request = request;
		Fingerprint = fingerprint;
		Priority = priority;
		Status = RequestStatus.Pending;
		NextAttemptAt = now.UtcTicks;
		ParentStage = parent?.Stage;
		ParentSeq = parent?.Seq;
		Depth = depth;
		PageType = pageType;
	}

	private RequestEntity()
	{
		Site = null!;
		Request = null!;
		Fingerprint = null!;
		PageType = null!;
	}

	public long Id { get; private set; }

	public Guid RunId { get; private set; }

	public string Site { get; private set; }

	public byte[] Request { get; private set; }

	public string Fingerprint { get; private set; }

	public int Priority { get; private set; }

	/// <summary>After the priority, deepest first; 0 in a first in, first out queue.</summary>
	public int Depth { get; private set; }

	/// <summary>Registry name, for counts by page type.</summary>
	public string PageType { get; private set; }

	public RequestStatus Status { get; private set; }

	/// <summary>Blocked attempts are not counted.</summary>
	public int Attempts { get; private set; }

	public int Blocks { get; private set; }

	/// <summary>Attempts that failed outside HTTP (storage, a handler); counted apart from <see cref="Attempts"/>.</summary>
	public int Errors { get; private set; }

	public long NextAttemptAt { get; private set; }

	public long? LeasedUntil { get; private set; }

	public string? ParentStage { get; private set; }

	public long? ParentSeq { get; private set; }

	public string? LastError { get; private set; }

	public QueuedRequest ToQueued(RequestSerializer serializer)
		=> new(
			Id,
			Site,
			serializer.Deserialize(Request),
			Fingerprint,
			Status,
			Attempts,
			Blocks,
			Errors,
			Ticks.ToTime(NextAttemptAt),
			Ticks.ToTime(LeasedUntil),
			EntryRefs.From(ParentStage, ParentSeq),
			LastError,
			Depth);
}
