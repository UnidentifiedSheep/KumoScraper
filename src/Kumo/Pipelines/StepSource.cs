using Kumo.Abstractions.Serialization;
using Kumo.Fetching;

namespace Kumo.Pipelines;

/// <summary>Pages of one type from a site, or the output of a step.</summary>
internal sealed record StepSource(Type Type, string? Site, string? Step)
{
	public static StepSource Pages(string site, Type page) => new(page, site, null);

	public static StepSource Output(string step, Type item) => new(item, null, step);

	public bool IsPages => Site is not null;

	public string Stage(TypeRegistry types) => Site is not null ? PageJournal.StageOf(types, Site, Type) : Step!;

	/// <summary>The stage whose completion this source waits for.</summary>
	public StageKey Producer => Site is not null ? StageKey.OfSite(Site) : StageKey.OfStep(Step!);
}
