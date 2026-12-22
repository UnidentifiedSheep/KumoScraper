namespace Kumo.Fetching;

public sealed class DomainRateLimiterOptions
{
	public int MaxConcurrencyPerHost { get; set; } = 2;

	/// <summary>Between the starts of two requests to one host.</summary>
	public TimeSpan MinDelay { get; set; } = TimeSpan.FromSeconds(1);

	/// <summary>Doubles on every block in a row, up to <see cref="MaxBlockedPause"/>.</summary>
	public TimeSpan BlockedPause { get; set; } = TimeSpan.FromSeconds(30);

	public TimeSpan MaxBlockedPause { get; set; } = TimeSpan.FromMinutes(10);
}
