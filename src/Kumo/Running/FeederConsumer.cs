using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;
using Kumo.Pipelines;

namespace Kumo.Running;

/// <summary>Items in, requests out to another site's queue.</summary>
internal sealed class FeederConsumer<T>(FeedStep step, Func<T, IEnumerable<Request>> feed, ConsumerContext context)
	: JournalConsumer(step, context)
{
	protected override async Task ConsumeAsync(Guid runId, JournalEntry entry, int attempt, CancellationToken cancellationToken)
	{
		var item = await LoadAsync<T>(runId, entry, cancellationToken).ConfigureAwait(false);
		var requests = feed(item).ToList();

		// An item has no page to resolve a relative URL against.
		if (requests.Find(r => !r.Url.IsAbsoluteUri) is { } relative)
			throw new ArgumentException($"StartFrom of site '{step.Site}' made a relative URL '{relative.Url}'.");

		await EnqueueAsync(runId, step.Site, entry, requests.Select(r => new NewRequest(r, null)).ToList(), cancellationToken)
			.ConfigureAwait(false);
	}
}
