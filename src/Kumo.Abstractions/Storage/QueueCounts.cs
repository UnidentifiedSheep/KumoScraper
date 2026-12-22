namespace Kumo.Abstractions.Storage;

public sealed record QueueCounts(int Pending, int Leased, int Done, int Rejected, int Failed)
{
	/// <summary>Nothing waits and nothing is being downloaded.</summary>
	public bool IsIdle => Pending == 0 && Leased == 0;
}
