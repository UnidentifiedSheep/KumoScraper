using System.Collections.Frozen;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Fetching.Verdicts;

namespace Kumo.Fetching;

/// <summary>
/// Downloads a site's queue: lease → limiter → fetch → classifiers → the handler of the verdict.
/// Retries go through the queue, so they survive a restart and do not hold a download slot while waiting.
/// </summary>
public sealed class SiteFetcher
{
	private readonly SiteOptions _site;
	private readonly IFetcher _fetcher;
	private readonly IReadOnlyList<IResponseClassifier> _classifiers;
	private readonly IRequestLimiter _limiter;
	private readonly IKumoStore _store;
	private readonly TimeProvider _time;
	private readonly FrozenDictionary<ResponseVerdictKind, IVerdictHandler> _handlers;

	public SiteFetcher(
		SiteOptions site,
		IFetcher fetcher,
		IReadOnlyList<IResponseClassifier> classifiers,
		IRequestLimiter limiter,
		IRetryStrategy retries,
		IKumoStore store,
		IRawStore raw,
		TypeRegistry types,
		TimeProvider time)
	{
		ArgumentNullException.ThrowIfNull(site);

		_site = site;
		_fetcher = fetcher;
		_classifiers = classifiers;
		_limiter = limiter;
		_store = store;
		_time = time;
		_handlers = new IVerdictHandler[]
		{
			new AcceptHandler(site.Name, store, raw, types),
			new RejectHandler(store),
			new FailHandler(store),
			new RetryHandler(store, retries, time),
			new BlockHandler(store, retries, time),
		}.ToFrozenDictionary(h => h.Kind);
	}

	/// <summary>Until nothing is pending or leased; waits for retries that are not due yet.</summary>
	public async Task RunUntilIdleAsync(Guid runId, CancellationToken cancellationToken)
	{
		while (true)
		{
			if (await ProcessDueAsync(runId, cancellationToken).ConfigureAwait(false) > 0)
				continue;

			if ((await _store.CountAsync(runId, _site.Name, cancellationToken).ConfigureAwait(false)).IsIdle)
				return;

			await Task.Delay(_site.PollInterval, _time, cancellationToken).ConfigureAwait(false);
		}
	}

	/// <summary>One pass over what is due now.</summary>
	/// <returns>How many requests were taken.</returns>
	public async Task<int> ProcessDueAsync(Guid runId, CancellationToken cancellationToken)
	{
		var leased = await _store.LeaseAsync(runId, _site.Name, _site.MaxConcurrency * 2, _site.LeaseFor, cancellationToken)
			.ConfigureAwait(false);

		await Parallel.ForEachAsync(
				leased,
				new ParallelOptions { MaxDegreeOfParallelism = _site.MaxConcurrency, CancellationToken = cancellationToken },
				(request, token) => new ValueTask(ProcessAsync(runId, request, token)))
			.ConfigureAwait(false);

		return leased.Count;
	}

	private async Task ProcessAsync(Guid runId, QueuedRequest queued, CancellationToken cancellationToken)
	{
		Response? response = null;
		Exception? error = null;

		using (await _limiter.AcquireAsync(queued.Request, cancellationToken).ConfigureAwait(false))
		{
			// After a long limiter wait the lease may be about to expire and the request handed out again.
			// Give it back untouched instead of downloading it twice; it does not use up an attempt.
			if (queued.LeasedUntil is { } leasedUntil && _time.GetUtcNow() + _site.Timeout >= leasedUntil)
			{
				await _store.RunAsync(runId, tx => tx.ReleaseAsync(queued.Id, leasedUntil, cancellationToken), cancellationToken)
					.ConfigureAwait(false);
				return;
			}

			try
			{
				response = await _fetcher.FetchAsync(queued.Request, cancellationToken).ConfigureAwait(false);
			}
			catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
			{
				error = e;
			}
		}

		var verdict = Classify(queued.Request, response, error);
		_limiter.Report(queued.Request, verdict);

		await _handlers[verdict.Kind]
			.HandleAsync(new Attempt(runId, queued, response, verdict), cancellationToken)
			.ConfigureAwait(false);
	}

	// A broken classifier fails the request with its error instead of leaving it to come back forever.
	private ResponseVerdict Classify(Request request, Response? response, Exception? error)
	{
		try
		{
			return ResponseClassifiers.Run(_classifiers, request, response, error);
		}
		catch (Exception e)
		{
			return ResponseVerdict.Fail($"Classifier failed: {e.GetType().Name}: {e.Message}");
		}
	}
}
