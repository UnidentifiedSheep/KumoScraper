namespace Kumo.Rotation;

public sealed class ProxyCheckOptions
{
	internal ProxyCheckOptions(Type checker) => Checker = checker;

	public Type Checker { get; }

	internal Uri? Url { get; init; }

	/// <summary>A check that takes longer counts as dead.</summary>
	public TimeSpan Timeout
	{
		get;
		set
		{
			ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
			field = value;
		}
	} = TimeSpan.FromSeconds(10);

	/// <summary>Checks at once.</summary>
	public int Concurrency
	{
		get;
		set
		{
			ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
			field = value;
		}
	} = 10;

	/// <summary>How long requests wait for a proxy to pass a recheck when none is alive, rechecking every <see cref="Recheck"/>; then the run fails. Zero: it fails at once.</summary>
	public TimeSpan WaitForLive
	{
		get;
		set
		{
			ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
			field = value;
		}
	} = TimeSpan.FromMinutes(5);

	/// <summary>The first wait before a dead proxy is checked again; it doubles up to 30 minutes, but not while no proxy is alive.</summary>
	public TimeSpan Recheck
	{
		get;
		set
		{
			ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
			field = value;
		}
	} = TimeSpan.FromMinutes(1);
}
