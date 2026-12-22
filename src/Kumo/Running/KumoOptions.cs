namespace Kumo.Running;

public sealed class KumoOptions
{
	/// <summary>How often idle consumers and the runner look again.</summary>
	public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);
}
