namespace Kumo.Fetching;

public sealed class DomainRateLimiterOptions
{
	public int MaxConcurrencyPerHost { get; set; } = 2;

	/// <summary>Between the starts of two requests to the same host.</summary>
	public TimeSpan MinDelay { get; set; } = TimeSpan.FromSeconds(1);

	/// <summary>Pause after the first block; doubles on every block in a row, up to <see cref="MaxBlockedPause"/>.</summary>
	public TimeSpan BlockedPause { get; set; } = TimeSpan.FromSeconds(30);

	public TimeSpan MaxBlockedPause { get; set; } = TimeSpan.FromMinutes(10);
}
