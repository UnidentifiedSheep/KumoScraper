namespace Kumo.Fetching;

/// <summary>Defaults for every host a site sets no limits for; a site's <see cref="SiteOptions.HostRate"/> and <see cref="SiteOptions.HostConcurrency"/> win.</summary>
public sealed class DomainRateLimiterOptions
{
	public int MaxConcurrencyPerHost { get; set; } = 2;

	/// <summary>Between the starts of two requests to one host.</summary>
	public TimeSpan MinDelay { get; set; } = TimeSpan.FromSeconds(1);

	/// <summary>Each delay is <see cref="MinDelay"/> ± this fraction of it.</summary>
	public double Jitter { get; set; } = Rate.DefaultJitter;

	/// <summary>Doubles on every block in a row, up to <see cref="MaxBlockedPause"/>.</summary>
	public TimeSpan BlockedPause { get; set; } = TimeSpan.FromSeconds(30);

	public TimeSpan MaxBlockedPause { get; set; } = TimeSpan.FromMinutes(10);

	internal Rate HostRate => Rate.Every(MinDelay).WithJitter(Jitter);
}
