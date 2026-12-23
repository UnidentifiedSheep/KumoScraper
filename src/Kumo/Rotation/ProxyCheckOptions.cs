namespace Kumo.Rotation;

public sealed class ProxyCheckOptions
{
	internal ProxyCheckOptions(Type checker) => Checker = checker;

	public Type Checker { get; }

	/// <summary>What <see cref="HttpProxyChecker"/> asks for through each proxy.</summary>
	public Uri? Url { get; set; }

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

	/// <summary>The first wait before a dead proxy is checked again; it doubles up to 30 minutes.</summary>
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
