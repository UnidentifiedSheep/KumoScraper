namespace Kumo.Abstractions.Storage;

/// <param name="Waiting">Of the pending ones, those whose next attempt is still ahead (a retry or a block).</param>
/// <param name="NextAttemptAt">The soonest of the waiting ones; null when none waits.</param>
public sealed record QueueCounts(int Pending, int Leased, int Done, int Rejected, int Failed, int Waiting = 0, DateTimeOffset? NextAttemptAt = null)
{
	public bool IsIdle => Pending == 0 && Leased == 0;

	public int Total => Pending + Leased + Done + Rejected + Failed;

	/// <summary>Pending and due now.</summary>
	public int Ready => Pending - Waiting;
}
