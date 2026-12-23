using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Storage;
using Kumo.Pipelines;

namespace Kumo.Running;

/// <summary>Pages in, requests out to the site's queue; relative URLs resolve against the page.</summary>
internal sealed class NavigatorConsumer<TPage>(NavigateStep step, IProcessor<TPage, Request> navigator, ConsumerContext context)
	: JournalConsumer(step, context)
	where TPage : Page
{
	protected override async Task ConsumeAsync(Guid runId, JournalEntry entry, int attempt, CancellationToken cancellationToken)
	{
		using var page = await LoadAsync<TPage>(runId, entry, cancellationToken).ConfigureAwait(false);
		var requests = await Process(navigator, page, runId, entry, attempt, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);

		var queued = requests
			.Select(r => r.Url.IsAbsoluteUri ? r : r with { Url = new Uri(page.Url, r.Url) })
			.Select(r => new NewRequest(r, From(entry)))
			.ToList();

		await EnqueueAsync(runId, Step.Source.Site!, entry, queued, cancellationToken).ConfigureAwait(false);
	}
}
