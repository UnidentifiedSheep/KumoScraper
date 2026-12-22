namespace Kumo.Storage.EntityFramework.Entities;

/// <summary>Where a consumer stopped. Written by <see cref="Journal"/>.</summary>
internal sealed class StageOffsetEntity
{
	public StageOffsetEntity(Guid runId, string consumer, int partition, long lastSeq)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(consumer);
		ArgumentOutOfRangeException.ThrowIfNegative(partition);
		ArgumentOutOfRangeException.ThrowIfNegative(lastSeq);

		RunId = runId;
		Consumer = consumer;
		Partition = partition;
		LastSeq = lastSeq;
	}

	private StageOffsetEntity() => Consumer = null!;

	public Guid RunId { get; private set; }

	public string Consumer { get; private set; }

	public int Partition { get; private set; }

	public long LastSeq { get; private set; }
}
