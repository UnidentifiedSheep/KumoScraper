namespace Kumo.Pipelines;

/// <summary>A site or a step; kept apart, since a site and a step may share a name.</summary>
internal readonly record struct StageKey(string Name, bool IsSite)
{
	public static StageKey OfSite(string name) => new(name, true);

	public static StageKey OfStep(string name) => new(name, false);
}
