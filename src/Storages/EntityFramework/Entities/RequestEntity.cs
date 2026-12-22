using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;

namespace Kumo.Storage.EntityFramework.Entities;

/// <summary>A queued request. Rows are changed by set-based statements; the rules live in <see cref="Queue"/>.</summary>
internal sealed class RequestEntity
{
	/// <summary>A new request: pending, due now, no attempts yet. The id is assigned by the database.</summary>
	public RequestEntity(
		Guid runId,
		string site,
		byte[] request,
		string fingerprint,
		int priority,
		DateTimeOffset now,
		EntryRef? parent)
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
	}

	private RequestEntity()
	{
		Site = null!;
		Request = null!;
		Fingerprint = null!;
	}

	public long Id { get; private set; }

	public Guid RunId { get; private set; }

	public string Site { get; private set; }

	public byte[] Request { get; private set; }

	public string Fingerprint { get; private set; }

	public int Priority { get; private set; }

	public RequestStatus Status { get; private set; }

	/// <summary>Downloads tried, without the blocked ones.</summary>
	public int Attempts { get; private set; }

	/// <summary>Times the site blocked or rate-limited this request.</summary>
	public int Blocks { get; private set; }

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
			Ticks.ToTime(NextAttemptAt),
			Ticks.ToTime(LeasedUntil),
			EntryRefs.From(ParentStage, ParentSeq),
			LastError);
}
