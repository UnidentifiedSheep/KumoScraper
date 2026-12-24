using System.Collections.Concurrent;
using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;
using Kumo.Failures;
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
	private readonly FailurePolicy _failures;
	private readonly TimeProvider _time;
	private readonly IProxyProvider? _proxies;
	private readonly LatencyMeter _latency = new();
	private int _failedLeases;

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
		IReadOnlyList<object>? owned = null,
		FailurePolicy? failures = null,
		IProxyProvider? proxies = null,
		IUserAgentProvider? agents = null,
		int? workers = null,
		DirectSinks? direct = null)
	{
		ArgumentNullException.ThrowIfNull(site);

		_site = site;
		_store = store;
		_logger = logger ?? NullLogger<SiteFetcher>.Instance;
		_owned = owned ?? [];
		_time = time;
		_failures = failures ?? new FailurePolicy(new DefaultKumoExceptionHandler(), store, "", _logger);
		Direct = direct ?? DirectSinks.None;
		_proxies = proxies;
		_attempt = new FetchAttempt(site, fetcher, classifiers, limiter, retries, verdicts, store, time, proxies, agents, Direct, _latency);
		_pool = new WorkerPool<QueuedRequest>(workers ?? site.Workers, site.PollInterval, time);
	}

	/// <summary>Sinks its pages go straight into; they complete with the run.</summary>
	public DirectSinks Direct { get; }

	public string Site => _site.Name;

	/// <summary>For the progress line; the latency starts over with each look.</summary>
	public SiteLive TakeLive() => new((_proxies as Rotation.RotatingProxyProvider)?.Counts, _latency.Take());

	public Task RunUntilIdleAsync(Guid runId, CancellationToken cancellationToken)
		=> _pool.RunAsync(
			(count, token) => LeaseAsync(runId, count, token),
			(request, token) => AttemptAsync(runId, request, token),
			async token => (await _store.CountAsync(runId, _site.Name, token).ConfigureAwait(false)).IsIdle,
			LogFailure,
			cancellationToken);

	/// <summary>Until cancelled: within a run more requests may come from navigators at any time.</summary>
	public Task RunAsync(Guid runId, CancellationToken cancellationToken)
		=> Task.WhenAll(
			_pool.RunAsync(
				(count, token) => LeaseAsync(runId, count, token),
				(request, token) => AttemptAsync(runId, request, token),
				_ => Task.FromResult(false),
				LogFailure,
				cancellationToken),
			Direct.RunAsync(runId, cancellationToken));

	/// <summary>One pass without waiting for more; for tests.</summary>
	public Task<int> ProcessDueAsync(Guid runId, CancellationToken cancellationToken)
		=> _pool.RunOnceAsync(
			(count, token) => LeaseAsync(runId, count, token),
			(request, token) => AttemptAsync(runId, request, token),
			LogFailure,
			cancellationToken);

	/// <summary>Disposes what was created for this run (fetcher, classifiers, strategy); shared services stay.</summary>
	public ValueTask DisposeAsync() => _owned.DisposeAllAsync();

	/// <summary>After a stop leases left unfinished are ours to give back; never throws, an unreleased lease just expires.</summary>
	public async Task ReleaseLeasesAsync(Guid runId)
	{
		foreach (var (id, leasedUntil) in _leased)
		{
			try
			{
				await _store.RunAsync(runId, tx => tx.ReleaseAsync(id, leasedUntil, CancellationToken.None), CancellationToken.None)
					.ConfigureAwait(false);
			}
			catch (Exception e)
			{
				LogReleaseFailed(_logger, e, id, _site.Name);
			}

			_leased.TryRemove(id, out _);
		}
	}

	private async Task<IReadOnlyList<QueuedRequest>> LeaseAsync(Guid runId, int count, CancellationToken cancellationToken)
	{
		IReadOnlyList<QueuedRequest> leased;
		try
		{
			leased = await _store.LeaseAsync(runId, _site.Name, count, _site.LeaseFor, cancellationToken).ConfigureAwait(false);
			_failedLeases = 0;
		}
		catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
		{
			var decision = await _failures.DecideAsync(FailureKind.Read, StageRole.Site, _site.Name, runId, e, ++_failedLeases)
				.ConfigureAwait(false);

			// On stop the runner cancels this loop.
			var delay = decision.Action switch
			{
				FailureAction.Stop => Timeout.InfiniteTimeSpan,
				FailureAction.Retry => decision.Delay,
				_ => _site.PollInterval,
			};
			await Task.Delay(delay, _time, cancellationToken).ConfigureAwait(false);
			return [];
		}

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
		catch (Exception e) when (!cancellationToken.IsCancellationRequested)
		{
			await HandleFailedAttemptAsync(runId, request, e).ConfigureAwait(false);
			return;
		}

		_leased.TryRemove(request.Id, out _);
	}

	// On stop the lease stays ours and is released when the runner stops the fetcher.
	private async Task HandleFailedAttemptAsync(Guid runId, QueuedRequest request, Exception exception)
	{
		// A direct sink's failure is decided as the sink's; a retry fetches the page again, as its body is kept nowhere.
		var (kind, role, stage, error) = exception is DirectSinkException { InnerException: { } inner } sink
			? (FailureKind.Entry, StageRole.Sink, sink.Step, inner)
			: (FailureKind.Request, StageRole.Site, _site.Name, exception);

		// Errors are counted apart from HTTP attempts: a storage blink is not the site's fault.
		var decision = await _failures.DecideAsync(kind, role, stage, runId, error, request.Errors + 1, request: request)
			.ConfigureAwait(false);
		if (decision.Action == FailureAction.Stop)
			return;

		_leased.TryRemove(request.Id, out _);
		var reason = FailurePolicy.Describe(error);
		try
		{
			await _store.RunAsync(
					runId,
					async tx =>
					{
						if (decision.Action == FailureAction.Retry)
						{
							await tx.RequeueAsync(request.Id, _time.GetUtcNow() + decision.Delay, reason, CancellationToken.None).ConfigureAwait(false);
							return;
						}

						await tx.FailAsync(request.Id, reason, CancellationToken.None).ConfigureAwait(false);
						await tx.RecordFailureAsync(new NewFailure(kind, FailureAction.Skip, stage, reason, RequestId: request.Id), CancellationToken.None)
							.ConfigureAwait(false);
					},
					CancellationToken.None)
				.ConfigureAwait(false);
		}
		catch (Exception e)
		{
			// The lease then expires and the request comes back.
			LogFailure(request, e);
		}
	}

	private void LogFailure(QueuedRequest request, Exception exception)
		=> LogRequestFailed(_logger, exception, request.Id, request.Request.Url, _site.Name);

	[LoggerMessage(Level = LogLevel.Warning, Message = "The lease of request {RequestId} of site {Site} could not be released; it comes back when the lease expires.")]
	private static partial void LogReleaseFailed(ILogger logger, Exception exception, long requestId, string site);

	[LoggerMessage(Level = LogLevel.Error, Message = "Request {RequestId} ({Url}) of site {Site} failed; it comes back when its lease expires.")]
	private static partial void LogRequestFailed(ILogger logger, Exception exception, long requestId, Uri url, string site);
}
