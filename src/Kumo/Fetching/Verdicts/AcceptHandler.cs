using Kumo.Abstractions.Http;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;

namespace Kumo.Fetching.Verdicts;

/// <summary>Stores the page: body in the raw store, then the journal entry and Complete in one transaction.</summary>
internal sealed class AcceptHandler(IKumoStore store, IRawStore raw, TypeRegistry types) : IVerdictHandler
{
	private readonly RequestSerializer _requests = new(types);

	public ResponseVerdictKind Kind => ResponseVerdictKind.Accept;

	public async Task HandleAsync(Attempt attempt, CancellationToken cancellationToken)
	{
		var response = attempt.Response
			?? throw new InvalidOperationException($"Request {attempt.Request.Id} was accepted without a response.");

		// The body goes first and outside the transaction: an orphan body is deleted with its run,
		// a journal entry without a body would be broken.
		var rawKey = await raw.PutAsync(attempt.RunId, response.Body, cancellationToken).ConfigureAwait(false);

		await store.RunAsync(attempt.RunId, async tx =>
		{
			await tx.AppendAsync(
					PageJournal.StageOf(types, attempt.Request.Site, attempt.Request.Request.PageType),
					[PageJournal.Entry(types, _requests, response, rawKey, attempt.Request.Parent)],
					cancellationToken)
				.ConfigureAwait(false);
			await tx.CompleteAsync(attempt.Request.Id, cancellationToken).ConfigureAwait(false);
		}, cancellationToken).ConfigureAwait(false);
	}
}
