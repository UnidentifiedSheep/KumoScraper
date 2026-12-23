using Kumo.Abstractions.Http;

namespace Kumo.Fetching;

/// <summary>One host: requests in flight, when the next may start, and pauses after blocks, for the host and for each proxy.</summary>
internal sealed class HostThrottle
{
	private readonly Lock _lock = new();
	private readonly LinkedList<TaskCompletionSource> _waiting = [];
	private readonly Dictionary<Uri, Lane> _proxies = [];
	private readonly Lane _host = new();
	private int _concurrency = int.MaxValue;
	private int _active;

	/// <summary>Limits only tighten: when sites share a host, the strictest wins.</summary>
	public void Tighten(Rate rate, int concurrency)
	{
		lock (_lock)
		{
			_host.Tighten(rate);
			_concurrency = Math.Min(_concurrency, concurrency);
		}
	}

	public async ValueTask EnterAsync(CancellationToken cancellationToken)
	{
		TaskCompletionSource turn;
		LinkedListNode<TaskCompletionSource> node;
		lock (_lock)
		{
			if (_active < _concurrency)
			{
				_active++;
				return;
			}

			turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			node = _waiting.AddLast(turn);
		}

		// A turn handed over before the cancellation stays ours; the caller gives it back.
		await using (cancellationToken.Register(() => Cancel(node, cancellationToken)).ConfigureAwait(false))
			await turn.Task.ConfigureAwait(false);
	}

	public void Exit()
	{
		lock (_lock)
		{
			_active--;
			while (_active < _concurrency && _waiting.First is { } next)
			{
				_waiting.RemoveFirst();
				_active++;
				next.Value.TrySetResult();
			}
		}
	}

	/// <summary>Null when the request may start now; otherwise how long to wait before asking again.</summary>
	public TimeSpan? Reserve(DateTimeOffset now, Uri? proxy, Rate? proxyRate, double random)
	{
		lock (_lock)
		{
			var lane = proxy is null ? null : LaneOf(proxy, proxyRate);
			var start = Max(_host.ReadyAt, lane?.ReadyAt ?? DateTimeOffset.MinValue);
			if (start > now)
				return start - now;

			_host.Started(now, random);
			lane?.Started(now, random);
			return null;
		}
	}

	/// <summary>A block through a proxy pauses that proxy on this host; without one, the whole host.</summary>
	public void Report(Uri? proxy, ResponseVerdict verdict, DateTimeOffset now, DomainRateLimiterOptions options)
	{
		lock (_lock)
		{
			var lane = proxy is null ? _host : LaneOf(proxy, null);
			if (verdict.Kind == ResponseVerdictKind.Blocked)
				lane.Block(now, verdict.RetryAfter, options);
			else if (verdict.Kind == ResponseVerdictKind.Accept)
				lane.Unblock();
		}
	}

	private Lane LaneOf(Uri proxy, Rate? rate)
	{
		if (!_proxies.TryGetValue(proxy, out var lane))
			_proxies[proxy] = lane = new Lane();

		if (rate is { } limit)
			lane.Tighten(limit);

		return lane;
	}

	private void Cancel(LinkedListNode<TaskCompletionSource> node, CancellationToken cancellationToken)
	{
		lock (_lock)
		{
			if (node.List is null)
				return;

			_waiting.Remove(node);
		}

		node.Value.TrySetCanceled(cancellationToken);
	}

	private static DateTimeOffset Max(DateTimeOffset first, DateTimeOffset second) => first > second ? first : second;

	private sealed class Lane
	{
		private Rate? _rate;
		private DateTimeOffset _nextStart;
		private DateTimeOffset _pausedUntil;
		private TimeSpan _pause;

		public DateTimeOffset ReadyAt => Max(_nextStart, _pausedUntil);

		public void Tighten(Rate rate) => _rate = _rate is { } current ? Rate.Stricter(current, rate) : rate;

		public void Started(DateTimeOffset now, double random) => _nextStart = now + (_rate?.NextInterval(random) ?? TimeSpan.Zero);

		public void Block(DateTimeOffset now, TimeSpan? retryAfter, DomainRateLimiterOptions options)
		{
			_pause = _pause == TimeSpan.Zero ? options.BlockedPause : Min(_pause * 2, options.MaxBlockedPause);
			_pausedUntil = Max(_pausedUntil, now + (retryAfter ?? _pause));
		}

		public void Unblock() => _pause = TimeSpan.Zero;

		private static TimeSpan Min(TimeSpan first, TimeSpan second) => first < second ? first : second;
	}
}
