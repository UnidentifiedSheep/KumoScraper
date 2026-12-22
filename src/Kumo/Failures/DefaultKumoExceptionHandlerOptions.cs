namespace Kumo.Failures;

public sealed class DefaultKumoExceptionHandlerOptions
{
	public int SinkRetries { get; set; } = 5;

	/// <summary>Doubles with each retry.</summary>
	public TimeSpan SinkFirstDelay { get; set; } = TimeSpan.FromSeconds(1);

	public TimeSpan RequestRetryDelay { get; set; } = TimeSpan.FromSeconds(30);

	/// <summary>Attempts after which a failing request is skipped (failed).</summary>
	public int RequestAttempts { get; set; } = 3;

	public int ReadRetries { get; set; } = 10;

	/// <summary>Doubles with each retry up to <see cref="ReadMaxDelay"/>.</summary>
	public TimeSpan ReadFirstDelay { get; set; } = TimeSpan.FromSeconds(1);

	public TimeSpan ReadMaxDelay { get; set; } = TimeSpan.FromMinutes(1);
}
