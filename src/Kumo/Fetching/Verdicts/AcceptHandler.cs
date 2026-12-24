using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;

namespace Kumo.Fetching.Verdicts;

internal sealed class AcceptHandler(IKumoStore store, IRawStore raw, TypeRegistry types) : IVerdictHandler
{
	private readonly RequestSerializer _requests = new(types);
	private readonly PageLoader _pages = new(store, raw, types);

	public ResponseVerdictKind Kind => ResponseVerdictKind.Accept;

	public async Task HandleAsync(Attempt attempt, CancellationToken cancellationToken)
	{
		var response = attempt.Response
			?? throw new InvalidOperationException($"Request {attempt.Request.Id} was accepted without a response.");

		if (attempt.Direct is { } direct && direct.Batches(attempt.Request.Request.PageType))
		{
			await HandOverAsync(attempt, direct, response, cancellationToken).ConfigureAwait(false);
			return;
		}

		if (attempt.Direct is { } single && single.Takes(attempt.Request.Request.PageType))
		{
			await WriteDirectAsync(attempt, single, response, cancellationToken).ConfigureAwait(false);

			// Once in the sinks, a stop must not cancel the commit: the page would only be fetched and written again.
			await CommitAsync(attempt, response, null, CancellationToken.None).ConfigureAwait(false);
			return;
		}

		// Body first: an orphan body goes with its run, an entry without a body would be broken.
		var rawKey = await raw.PutAsync(attempt.RunId, response.Body, cancellationToken).ConfigureAwait(false);
		await CommitAsync(attempt, response, rawKey, cancellationToken).ConfigureAwait(false);
	}

	private async Task WriteDirectAsync(Attempt attempt, DirectSinks direct, Response response, CancellationToken cancellationToken)
	{
		using var page = await PageAsync(attempt, direct, response, cancellationToken).ConfigureAwait(false);
		await direct.WriteAsync(page, Origin(attempt), cancellationToken).ConfigureAwait(false);
	}

	// Handed over, the request stays leased until its batch is committed; this attempt is done.
	private async Task HandOverAsync(Attempt attempt, DirectSinks direct, Response response, CancellationToken cancellationToken)
	{
		var page = await PageAsync(attempt, direct, response, cancellationToken).ConfigureAwait(false);
		try
		{
			var stage = PageJournal.StageOf(types, attempt.Request.Site, attempt.Request.Request.PageType);
			var entry = PageJournal.Entry(types, _requests, response, null, attempt.Request.Parent, attempt.Proxy, attempt.Request.Depth);
			await direct.HandOverAsync(new DirectPage(page, Origin(attempt), attempt.Request, stage, entry), cancellationToken).ConfigureAwait(false);
		}
		catch
		{
			page.Dispose();
			throw;
		}
	}

	private async Task<Page> PageAsync(Attempt attempt, DirectSinks direct, Response response, CancellationToken cancellationToken)
	{
		var type = attempt.Request.Request.PageType;
		var depth = direct.ParentDepth(type);
		var parent = depth > 0 && attempt.Request.Parent is { } reference
			? await _pages.LoadAsync(attempt.RunId, reference, depth - 1, cancellationToken).ConfigureAwait(false)
			: null;

		return Page.Create(type, response, parent, ownsParent: true);
	}

	// The request, not a journal entry, is what comes again after a crash, so it gives the origin.
	private static ItemOrigin Origin(Attempt attempt) => new(attempt.RunId, attempt.Request.Site, attempt.Request.Id);

	private Task CommitAsync(Attempt attempt, Response response, string? rawKey, CancellationToken cancellationToken)
		=> store.RunAsync(attempt.RunId, async tx =>
		{
			await tx.AppendAsync(
					PageJournal.StageOf(types, attempt.Request.Site, attempt.Request.Request.PageType),
					[PageJournal.Entry(types, _requests, response, rawKey, attempt.Request.Parent, attempt.Proxy, attempt.Request.Depth)],
					cancellationToken)
				.ConfigureAwait(false);
			await tx.CompleteAsync(attempt.Request.Id, cancellationToken).ConfigureAwait(false);
		}, cancellationToken);
}
