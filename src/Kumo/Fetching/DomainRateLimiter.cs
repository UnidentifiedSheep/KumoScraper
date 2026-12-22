using System.Collections.Concurrent;
using Kumo.Abstractions.Http;

namespace Kumo.Fetching;

/// <summary>Per host: a concurrency limit, a minimum delay between starts and a pause when the host blocks us.</summary>
public sealed class DomainRateLimiter(DomainRateLimiterOptions options, TimeProvider time) : IRequestLimiter, IDisposable
{
	private readonly ConcurrentDictionary<string, Host> _hosts = new(StringComparer.OrdinalIgnoreCase);

	public async ValueTask<IDisposable> AcquireAsync(Request request, CancellationToken cancellationToken)
	{
		var host = HostOf(request);
		await host.Slots.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			// A pause may start while we wait, so the start time is decided again after every wait.
			while (host.Reserve(time.GetUtcNow(), options.MinDelay) is { } wait)
				await Task.Delay(wait, time, cancellationToken).ConfigureAwait(false);

			return new Release(host.Slots);
		}
		catch
		{
			host.Slots.Release();
			throw;
		}
	}

	public void Report(Request request, ResponseVerdict verdict)
		=> HostOf(request).Report(verdict, time.GetUtcNow(), options);

	public void Dispose()
	{
		foreach (var host in _hosts.Values)
			host.Slots.Dispose();
	}

	private Host HostOf(Request request)
	{
		ArgumentNullException.ThrowIfNull(request);
		return _hosts.GetOrAdd(request.Url.IdnHost, _ => new Host(options.MaxConcurrencyPerHost));
	}

	private sealed class Host(int concurrency)
	{
		private readonly Lock _lock = new();
		private DateTimeOffset _nextStart;
		private DateTimeOffset _pausedUntil;
		private TimeSpan _pause;

		public SemaphoreSlim Slots { get; } = new(concurrency, concurrency);

		/// <returns>How long to wait, or <c>null</c> when the request may start now (and the slot is taken).</returns>
		public TimeSpan? Reserve(DateTimeOffset now, TimeSpan minDelay)
		{
			lock (_lock)
			{
				var start = Max(Max(now, _nextStart), _pausedUntil);
				if (start > now)
					return start - now;

				_nextStart = now + minDelay;
				return null;
			}
		}

		public void Report(ResponseVerdict verdict, DateTimeOffset now, DomainRateLimiterOptions options)
		{
			lock (_lock)
			{
				if (verdict.Kind == ResponseVerdictKind.Blocked)
				{
					_pause = _pause == TimeSpan.Zero ? options.BlockedPause : Min(_pause * 2, options.MaxBlockedPause);
					_pausedUntil = Max(_pausedUntil, now + (verdict.RetryAfter ?? _pause));
				}
				else if (verdict.Kind == ResponseVerdictKind.Accept)
				{
					_pause = TimeSpan.Zero;
				}
			}
		}

		private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

		private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
	}

	private sealed class Release(SemaphoreSlim slots) : IDisposable
	{
		private int _released;

		public void Dispose()
		{
			if (Interlocked.Exchange(ref _released, 1) == 0)
				slots.Release();
		}
	}
}
