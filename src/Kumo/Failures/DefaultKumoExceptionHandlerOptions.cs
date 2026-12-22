namespace Kumo.Failures;

public sealed class DefaultKumoExceptionHandlerOptions
{
	public int SinkRetries { get; set; } = 5;

	/// <summary>Doubles with each retry.</summary>
	public TimeSpan SinkFirstDelay { get; set; } = TimeSpan.FromSeconds(1);

	/// <summary>Errors outside HTTP (storage, a handler) a request may have before it fails; HTTP attempts do not count.</summary>
	public int RequestRetries { get; set; } = 4;

	/// <summary>Doubles with each retry up to <see cref="RequestMaxDelay"/>.</summary>
	public TimeSpan RequestFirstDelay { get; set; } = TimeSpan.FromSeconds(30);

	public TimeSpan RequestMaxDelay { get; set; } = TimeSpan.FromMinutes(10);

	public int ReadRetries { get; set; } = 10;

	/// <summary>Doubles with each retry up to <see cref="ReadMaxDelay"/>.</summary>
	public TimeSpan ReadFirstDelay { get; set; } = TimeSpan.FromSeconds(1);

	public TimeSpan ReadMaxDelay { get; set; } = TimeSpan.FromMinutes(1);
}
