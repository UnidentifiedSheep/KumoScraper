using System.Collections.Concurrent;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;
using Kumo.Fetching.Verdicts;
using Kumo.Running;
using Kumo.Workers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kumo.Fetching;

internal sealed partial class SiteFetcher : IAsyncDisposable
{
	private readonly SiteOptions _site;
	private readonly IKumoStore _store;
	private readonly ILogger _logger;
	private readonly FetchAttempt _attempt;
	private readonly WorkerPool<QueuedRequest> _pool;
	private readonly IReadOnlyList<object> _owned;
	private readonly ConcurrentDictionary<long, DateTimeOffset> _leased = new();

	public SiteFetcher(
		SiteOptions site,
		IFetcher fetcher,
		IReadOnlyList<IResponseClassifier> classifiers,
		IRequestLimiter limiter,
		IRetryStrategy retries,
		VerdictDispatcher verdicts,
		IKumoStore store,
		TimeProvider time,
		ILogger<SiteFetcher>? logger = null,
		IReadOnlyList<object>? owned = null)
	{
		ArgumentNullException.ThrowIfNull(site);

		_site = site;
		_store = store;
		_logger = logger ?? NullLogger<SiteFetcher>.Instance;
		_owned = owned ?? [];
		_attempt = new FetchAttempt(site, fetcher, classifiers, limiter, retries, verdicts, store, time);
		_pool = new WorkerPool<QueuedRequest>(site.MaxConcurrency, site.PollInterval, time);
	}

	public Task RunUntilIdleAsync(Guid runId, CancellationToken cancellationToken)
		=> _pool.RunAsync(
			(count, token) => LeaseAsync(runId, count, token),
			(request, token) => AttemptAsync(runId, request, token),
			async token => (await _store.CountAsync(runId, _site.Name, token).ConfigureAwait(false)).IsIdle,
			LogFailure,
			cancellationToken);

	/// <summary>Until cancelled: within a run more requests may come from navigators at any time.</summary>
	public Task RunAsync(Guid runId, CancellationToken cancellationToken)
		=> _pool.RunAsync(
			(count, token) => LeaseAsync(runId, count, token),
			(request, token) => AttemptAsync(runId, request, token),
			_ => Task.FromResult(false),
			LogFailure,
			cancellationToken);

	/// <summary>One pass without waiting for more; for tests.</summary>
	public Task<int> ProcessDueAsync(Guid runId, CancellationToken cancellationToken)
		=> _pool.RunOnceAsync(
			(count, token) => LeaseAsync(runId, count, token),
			(request, token) => AttemptAsync(runId, request, token),
			LogFailure,
			cancellationToken);

	/// <summary>Disposes what was created for this run (fetcher, classifiers, strategy); shared services stay.</summary>
	public ValueTask DisposeAsync() => _owned.DisposeAllAsync();

	/// <summary>After a stop: leases of requests left unfinished are ours, so nobody has to wait for them to expire.</summary>
	public async Task ReleaseLeasesAsync(Guid runId)
	{
		foreach (var (id, leasedUntil) in _leased)
		{
			await _store.RunAsync(runId, tx => tx.ReleaseAsync(id, leasedUntil, CancellationToken.None), CancellationToken.None)
				.ConfigureAwait(false);
			_leased.TryRemove(id, out _);
		}
	}

	private async Task<IReadOnlyList<QueuedRequest>> LeaseAsync(Guid runId, int count, CancellationToken cancellationToken)
	{
		var leased = await _store.LeaseAsync(runId, _site.Name, count, _site.LeaseFor, cancellationToken).ConfigureAwait(false);
		foreach (var request in leased)
			_leased[request.Id] = request.LeasedUntil!.Value;

		return leased;
	}

	private async Task AttemptAsync(Guid runId, QueuedRequest request, CancellationToken cancellationToken)
	{
		try
		{
			await _attempt.RunAsync(runId, request, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception) when (!cancellationToken.IsCancellationRequested)
		{
			// A failed attempt keeps its lease to expire, so a broken request does not spin.
			_leased.TryRemove(request.Id, out _);
			throw;
		}

		_leased.TryRemove(request.Id, out _);
	}

	private void LogFailure(QueuedRequest request, Exception exception)
		=> LogRequestFailed(_logger, exception, request.Id, request.Request.Url, _site.Name);

	[LoggerMessage(Level = LogLevel.Error, Message = "Request {RequestId} ({Url}) of site {Site} failed; it comes back when its lease expires.")]
	private static partial void LogRequestFailed(ILogger logger, Exception exception, long requestId, Uri url, string site);
}
