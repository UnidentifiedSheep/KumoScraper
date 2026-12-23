namespace Kumo.Running;

public sealed class KumoOptions
{
	/// <summary>How often idle consumers and the runner look again.</summary>
	public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

	/// <summary>How often a running run logs its progress (queues, rps, items, failures); zero turns it off.</summary>
	public TimeSpan ProgressInterval { get; set; } = TimeSpan.FromMinutes(1);

	/// <summary>How often the retention of each pipeline runs in the background; the last time is kept in storage.</summary>
	public TimeSpan RetentionInterval { get; set; } = TimeSpan.FromDays(1);
}
