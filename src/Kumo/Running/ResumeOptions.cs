namespace Kumo.Running;

public sealed class ResumeOptions : RunOptions
{
	/// <summary>The old process is known to be dead: take its leased requests now instead of waiting for the leases to expire.</summary>
	public bool ReleaseLeases { get; set; }
}
