using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;
using Kumo.Fetching.Verdicts;
using Kumo.Workers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kumo.Fetching;

/// <summary>
/// Downloads a site's queue: a pool of <see cref="SiteOptions.MaxConcurrency"/> workers takes leased requests
/// and runs one <see cref="FetchAttempt"/> each. Retries go through the queue, so they survive a restart
/// and do not hold a worker while waiting.
/// </summary>
internal sealed partial class SiteFetcher
{
	private readonly SiteOptions _site;
	private readonly IKumoStore _store;
	private readonly ILogger _logger;
	private readonly FetchAttempt _attempt;
	private readonly WorkerPool<QueuedRequest> _pool;

	public SiteFetcher(
		SiteOptions site,
		IFetcher fetcher,
		IReadOnlyList<IResponseClassifier> classifiers,
		IRequestLimiter limiter,
		IRetryStrategy retries,
		VerdictDispatcher verdicts,
		IKumoStore store,
		TimeProvider time,
		ILogger<SiteFetcher>? logger = null)
	{
		ArgumentNullException.ThrowIfNull(site);

		_site = site;
		_store = store;
		_logger = logger ?? NullLogger<SiteFetcher>.Instance;
		_attempt = new FetchAttempt(site, fetcher, classifiers, limiter, retries, verdicts, store, time);
		_pool = new WorkerPool<QueuedRequest>(site.MaxConcurrency, site.PollInterval, time);
	}

	/// <summary>Until nothing is pending, leased or in progress; waits for retries that are not due yet.</summary>
	public Task RunUntilIdleAsync(Guid runId, CancellationToken cancellationToken)
		=> _pool.RunAsync(
			(count, token) => LeaseAsync(runId, count, token),
			(request, token) => _attempt.RunAsync(runId, request, token),
			async token => (await _store.CountAsync(runId, _site.Name, token).ConfigureAwait(false)).IsIdle,
			LogFailure,
			cancellationToken);

	/// <summary>One pass over what is due now, without waiting for more; handy in tests.</summary>
	/// <returns>How many requests were taken.</returns>
	public Task<int> ProcessDueAsync(Guid runId, CancellationToken cancellationToken)
		=> _pool.RunOnceAsync(
			(count, token) => LeaseAsync(runId, count, token),
			(request, token) => _attempt.RunAsync(runId, request, token),
			LogFailure,
			cancellationToken);

	private Task<IReadOnlyList<QueuedRequest>> LeaseAsync(Guid runId, int count, CancellationToken cancellationToken)
		=> _store.LeaseAsync(runId, _site.Name, count, _site.LeaseFor, cancellationToken);

	// The request comes back when its lease expires.
	private void LogFailure(QueuedRequest request, Exception exception)
		=> LogRequestFailed(_logger, exception, request.Id, request.Request.Url, _site.Name);

	[LoggerMessage(Level = LogLevel.Error, Message = "Request {RequestId} ({Url}) of site {Site} failed; it comes back when its lease expires.")]
	private static partial void LogRequestFailed(ILogger logger, Exception exception, long requestId, Uri url, string site);
}
