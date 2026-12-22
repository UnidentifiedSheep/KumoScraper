using Kumo.Abstractions.Storage;

namespace Kumo.Storage.EntityFramework.Entities;

internal sealed class StageItemEntity
{
	/// <summary><see cref="Seq"/> is assigned by <see cref="Journal"/> on append.</summary>
	public StageItemEntity(Guid runId, string stage, NewJournalEntry entry)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(stage);
		ArgumentNullException.ThrowIfNull(entry);
		ArgumentException.ThrowIfNullOrWhiteSpace(entry.Type);

		RunId = runId;
		Stage = stage;
		Type = entry.Type;
		Payload = entry.Payload.ToArray();
		ParentStage = entry.Parent?.Stage;
		ParentSeq = entry.Parent?.Seq;
	}

	private StageItemEntity()
	{
		Stage = null!;
		Type = null!;
		Payload = null!;
	}

	public Guid RunId { get; private set; }

	public string Stage { get; private set; }

	public long Seq { get; private set; }

	public string Type { get; private set; }

	public byte[] Payload { get; private set; }

	public string? ParentStage { get; private set; }

	public long? ParentSeq { get; private set; }

	public JournalEntry ToEntry() => new(Seq, Type, Payload, EntryRefs.From(ParentStage, ParentSeq));
}
