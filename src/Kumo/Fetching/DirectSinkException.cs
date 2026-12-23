namespace Kumo.Fetching;

/// <summary>A direct sink failed: decided as the sink's failure, not the request's.</summary>
internal sealed class DirectSinkException(string step, Exception inner) : Exception($"Direct sink '{step}' failed.", inner)
{
	public string Step { get; } = step;
}
