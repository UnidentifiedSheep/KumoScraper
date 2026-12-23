namespace Kumo.Fetching;

/// <summary>How often requests may start: an interval between starts, spread by a jitter so the pace does not look machine-made.</summary>
public readonly record struct Rate
{
	public const double DefaultJitter = 0.1;

	private Rate(TimeSpan interval, double jitter)
	{
		Interval = interval;
		Jitter = jitter;
	}

	public static Rate Unlimited { get; } = new(TimeSpan.Zero, 0);

	public TimeSpan Interval { get; }

	/// <summary>Each interval is the base one ± this fraction of it.</summary>
	public double Jitter { get; }

	public static Rate PerSecond(double requests) => Every(TimeSpan.FromSeconds(1 / Positive(requests)));

	public static Rate PerMinute(double requests) => Every(TimeSpan.FromMinutes(1 / Positive(requests)));

	public static Rate Every(TimeSpan interval)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(interval, TimeSpan.Zero);
		return new Rate(interval, DefaultJitter);
	}

	public Rate WithJitter(double fraction)
	{
		ArgumentOutOfRangeException.ThrowIfNegative(fraction);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(fraction, 1);
		return new Rate(Interval, fraction);
	}

	/// <summary>The longer interval of the two.</summary>
	public static Rate Stricter(Rate first, Rate second) => first.Interval >= second.Interval ? first : second;

	public override string ToString()
		=> Interval == TimeSpan.Zero ? "unlimited" : $"every {Interval.TotalSeconds:0.###} s ± {Jitter:P0}";

	/// <param name="random">From 0 to 1: 0 gives the shortest interval, 1 the longest.</param>
	internal TimeSpan NextInterval(double random) => Interval * (1 + (Jitter * ((2 * random) - 1)));

	private static double Positive(double requests)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requests);
		return requests;
	}
}
