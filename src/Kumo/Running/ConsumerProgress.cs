namespace Kumo.Running;

internal readonly record struct ConsumerProgress(long Offset, long LastSeq)
{
	public bool CaughtUp => Offset >= LastSeq;
}
