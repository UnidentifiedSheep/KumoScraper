using Kumo.Abstractions.Storage;

namespace Kumo.Running;

internal readonly record struct ConsumerProgress(long Offset, long LastSeq, Partition Partition)
{
	/// <summary>The next entry of the partition after the offset is beyond the journal; seq starts at 1.</summary>
	public bool CaughtUp => Next > LastSeq;

	private long Next => Offset > 0 ? Offset + Partition.Count : Partition.Index > 0 ? Partition.Index : Partition.Count;
}
