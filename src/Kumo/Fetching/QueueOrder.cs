namespace Kumo.Fetching;

/// <summary>Which ready request of a site goes next after its priority.</summary>
public enum QueueOrder
{
	/// <summary>Requests of the deepest page first: a card's JSON and images right after the card, so an item is whole while the crawl goes on.</summary>
	ChildrenFirst,

	/// <summary>In the order they were queued.</summary>
	Fifo,
}
