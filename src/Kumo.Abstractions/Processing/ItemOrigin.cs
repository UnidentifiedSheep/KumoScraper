namespace Kumo.Abstractions.Processing;

/// <summary>Where an item sits in its journal, or for a direct sink the site and id of the page's request; the same after a crash or resume, new after reprocessing its step.</summary>
public sealed record ItemOrigin(Guid RunId, string Stage, long Seq)
{
	/// <summary>For an upsert when the item has no key of its own.</summary>
	public string Key => $"{RunId:N}:{Stage}:{Seq}";
}
