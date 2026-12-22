using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;
using Kumo.Fetching.Verdicts;

namespace Kumo.Fetching;

/// <summary>One attempt at one leased request: limiter → fetch → classifiers → limiter feedback → verdict handler.</summary>
internal sealed class FetchAttempt(
	SiteOptions site,
	IFetcher fetcher,
	IReadOnlyList<IResponseClassifier> classifiers,
	IRequestLimiter limiter,
	IRetryStrategy retries,
	VerdictDispatcher verdicts,
	IKumoStore store,
	TimeProvider time)
{
	public async Task RunAsync(Guid runId, QueuedRequest queued, CancellationToken cancellationToken)
	{
		Response? response = null;
		Exception? error = null;

		using (await limiter.AcquireAsync(queued.Request, cancellationToken).ConfigureAwait(false))
		{
			// After a long limiter wait the lease may be about to expire and the request handed out again.
			// Give it back untouched instead of downloading it twice; it does not use up an attempt.
			if (queued.LeasedUntil is { } leasedUntil && time.GetUtcNow() + site.Timeout >= leasedUntil)
			{
				await store.RunAsync(runId, tx => tx.ReleaseAsync(queued.Id, leasedUntil, cancellationToken), cancellationToken)
					.ConfigureAwait(false);
				return;
			}

			try
			{
				response = await fetcher.FetchAsync(queued.Request, cancellationToken).ConfigureAwait(false);
			}
			catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
			{
				error = e;
			}
		}

		var verdict = ResponseClassifiers.Run(classifiers, queued.Request, response, error);
		limiter.Report(queued.Request, verdict);

		await verdicts.HandleAsync(new Attempt(runId, queued, response, verdict, retries), cancellationToken).ConfigureAwait(false);
	}
}
