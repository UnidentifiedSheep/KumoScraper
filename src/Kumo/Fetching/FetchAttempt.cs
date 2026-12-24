using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;
using Kumo.Fetching.Verdicts;

namespace Kumo.Fetching;

internal sealed class FetchAttempt(
	SiteOptions site,
	IFetcher fetcher,
	IReadOnlyList<IResponseClassifier> classifiers,
	IRequestLimiter limiter,
	IRetryStrategy retries,
	VerdictDispatcher verdicts,
	IKumoStore store,
	TimeProvider time,
	IProxyProvider? proxies = null,
	IUserAgentProvider? agents = null,
	DirectSinks? direct = null,
	LatencyMeter? latency = null)
{
	public async Task RunAsync(Guid runId, QueuedRequest queued, CancellationToken cancellationToken)
	{
		Response? response = null;
		Exception? error = null;

		// The proxy first: the limiter keeps a pace and a pause per proxy as well as per host.
		var proxy = proxies is null ? null : await proxies.GetProxyAsync(queued.Request, cancellationToken).ConfigureAwait(false);
		var agent = agents is null ? null : await agents.GetUserAgentAsync(queued.Request, cancellationToken).ConfigureAwait(false);
		var context = new FetchContext(proxy, agent);

		using (await limiter.AcquireAsync(queued.Request, context, cancellationToken).ConfigureAwait(false))
		{
			// The limiter wait ate the lease: give it back rather than download twice.
			if (queued.LeasedUntil is { } leasedUntil && time.GetUtcNow() + site.Timeout >= leasedUntil)
			{
				await store.RunAsync(runId, tx => tx.ReleaseAsync(queued.Id, leasedUntil, cancellationToken), cancellationToken)
					.ConfigureAwait(false);
				return;
			}

			var started = time.GetTimestamp();
			try
			{
				response = await fetcher.FetchAsync(queued.Request, context, cancellationToken).ConfigureAwait(false);
				latency?.Record(queued.Request.Url.IdnHost, time.GetElapsedTime(started));
			}
			catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
			{
				error = e;
			}
		}

		var verdict = ResponseClassifiers.Run(classifiers, queued.Request, response, error, queued.Attempts);
		var outcome = new FetchOutcome(queued.Request, response, error, verdict) { Attempt = queued.Attempts };
		limiter.Report(context, outcome);
		if (proxy is not null)
			proxies!.Report(proxy, outcome);

		await verdicts.HandleAsync(new Attempt(runId, queued, response, verdict, retries, direct, proxy, site), cancellationToken).ConfigureAwait(false);
	}
}
