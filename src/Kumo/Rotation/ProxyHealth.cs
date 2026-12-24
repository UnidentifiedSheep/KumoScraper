using System.Collections.Concurrent;
using Kumo.Abstractions.Http;
using Microsoft.Extensions.Logging;

namespace Kumo.Rotation;

/// <summary>Which proxies are alive: each is checked at the start and after it gave no response; dead ones again now and then.</summary>
internal sealed partial class ProxyHealth : IAsyncDisposable
{
	private static readonly TimeSpan LongestRecheck = TimeSpan.FromMinutes(30);

	private readonly IProxyChecker _checker;
	private readonly ProxyCheckOptions _options;
	private readonly string _site;
	private readonly TimeProvider _time;
	private readonly ILogger _logger;
	private readonly SemaphoreSlim _slots;
	private readonly CancellationTokenSource _stop = new();
	private readonly ConcurrentDictionary<Proxy, State> _states = new();
	private readonly ConcurrentDictionary<Task, byte> _watching = new();
	private readonly Lock _lock = new();
	private TaskCompletionSource _changed = Signal();
	private TaskCompletionSource _hurry = Signal();
	private DateTimeOffset? _starvingSince;

	// Checks whose answer can still bring a proxy in; rechecks of dead ones are not among them.
	private int _pending;
	private int _firstChecks;

	public ProxyHealth(IProxyChecker checker, ProxyCheckOptions options, string site, TimeProvider time, ILogger logger)
	{
		_checker = checker;
		_options = options;
		_site = site;
		_time = time;
		_logger = logger;
		_slots = new SemaphoreSlim(options.Concurrency);
	}

	private enum State
	{
		Checking,
		Alive,
		Dead,
	}

	/// <summary>Completes on the next change; take it before looking, so no change is missed.</summary>
	public Task Changed
	{
		get
		{
			lock (_lock)
				return _changed.Task;
		}
	}

	public bool HasPendingChecks
	{
		get
		{
			lock (_lock)
				return _pending > 0;
		}
	}

	public bool IsAlive(Proxy proxy) => _states.TryGetValue(proxy, out var state) && state == State.Alive;

	public bool IsDead(Proxy proxy) => _states.TryGetValue(proxy, out var state) && state == State.Dead;

	/// <summary>No proxy is alive and no check can bring one in: dead ones are rechecked at once and then every <see cref="ProxyCheckOptions.Recheck"/>. Returns since when.</summary>
	public DateTimeOffset Starve()
	{
		TaskCompletionSource hurry;
		DateTimeOffset since;
		lock (_lock)
		{
			if (_starvingSince is { } already)
				return already;

			since = _time.GetUtcNow();
			_starvingSince = since;
			hurry = _hurry;
			_hurry = Signal();
		}

		LogStarving(_logger, _site, _options.WaitForLive);
		hurry.TrySetResult();
		return since;
	}

	public void Start(IEnumerable<Proxy> proxies)
	{
		var all = proxies.Distinct().ToArray();
		lock (_lock)
		{
			foreach (var proxy in all)
				_states[proxy] = State.Checking;

			_pending = all.Length;
			_firstChecks = all.Length;
		}

		foreach (var proxy in all)
			Watch(WatchAsync(proxy, first: true));
	}

	/// <summary>It gave no response: out of the rotation until it passes a check.</summary>
	public void Suspect(Proxy proxy)
	{
		if (_stop.IsCancellationRequested)
			return;

		lock (_lock)
		{
			if (!_states.TryUpdate(proxy, State.Checking, State.Alive))
				return;

			_pending++;
		}

		Watch(WatchAsync(proxy, first: false));
	}

	public async ValueTask DisposeAsync()
	{
		await _stop.CancelAsync().ConfigureAwait(false);
		try
		{
			await Task.WhenAll(_watching.Keys).ConfigureAwait(false);
		}
		catch (Exception)
		{
			// Stopped or already logged.
		}

		_stop.Dispose();
		_slots.Dispose();
	}

	private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

	private async Task WatchAsync(Proxy proxy, bool first)
	{
		var alive = await CheckAsync(proxy).ConfigureAwait(false);
		Settle(proxy, alive, first);
		if (alive)
			return;

		var delay = _options.Recheck;
		do
		{
			LogDead(_logger, proxy, _site, delay);
			await SleepAsync(delay).ConfigureAwait(false);
			delay = IsStarving ? _options.Recheck : delay * 2 < LongestRecheck ? delay * 2 : LongestRecheck;
		}
		while (!await CheckAsync(proxy).ConfigureAwait(false));

		Revive(proxy);
	}

	private bool IsStarving
	{
		get
		{
			lock (_lock)
				return _starvingSince is not null;
		}
	}

	// Cut short when the site runs out of live proxies: a recheck half an hour away is too far then.
	private async Task SleepAsync(TimeSpan delay)
	{
		Task hurry;
		lock (_lock)
		{
			hurry = _hurry.Task;
			if (_starvingSince is not null && delay > _options.Recheck)
				delay = _options.Recheck;
		}

		using var wake = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
		var sleeping = Task.Delay(delay, _time, wake.Token);
		await Task.WhenAny(sleeping, hurry).ConfigureAwait(false);
		await wake.CancelAsync().ConfigureAwait(false);
		_stop.Token.ThrowIfCancellationRequested();
	}

	private async Task<bool> CheckAsync(Proxy proxy)
	{
		await _slots.WaitAsync(_stop.Token).ConfigureAwait(false);
		try
		{
			using var timeout = new CancellationTokenSource(_options.Timeout, _time);
			using var check = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, timeout.Token);
			return await _checker.IsAliveAsync(proxy, check.Token).ConfigureAwait(false);
		}
		catch (Exception e) when (!_stop.IsCancellationRequested)
		{
			LogCheckFailed(_logger, e, proxy, _site);
			return false;
		}
		finally
		{
			_slots.Release();
		}
	}

	private void Settle(Proxy proxy, bool alive, bool first)
	{
		lock (_lock)
		{
			_states[proxy] = alive ? State.Alive : State.Dead;
			_pending--;
			if (alive)
				_starvingSince = null;

			if (first && --_firstChecks == 0)
			{
				var states = _states.Values.ToArray();
				var live = states.Count(s => s == State.Alive);
				LogChecked(_logger, _site, live, states.Length);
			}

			Notify();
		}
	}

	private void Revive(Proxy proxy)
	{
		lock (_lock)
		{
			_states[proxy] = State.Alive;
			_starvingSince = null;
			Notify();
		}

		LogAlive(_logger, proxy, _site);
	}

	private void Notify()
	{
		var changed = _changed;
		_changed = Signal();
		changed.TrySetResult();
	}

	private void Watch(Task watching)
	{
		_watching[watching] = 0;
		_ = watching.ContinueWith(
			done =>
			{
				_watching.TryRemove(done, out _);
				if (done.Exception is { } e && !_stop.IsCancellationRequested)
					LogWatchFailed(_logger, e, _site);
			},
			CancellationToken.None,
			TaskContinuationOptions.ExecuteSynchronously,
			TaskScheduler.Default);
	}

	[LoggerMessage(Level = LogLevel.Information, Message = "Site {Site}: {Alive} of {Count} proxies alive.")]
	private static partial void LogChecked(ILogger logger, string site, int alive, int count);

	[LoggerMessage(Level = LogLevel.Warning, Message = "Site {Site}: no proxy is alive; requests wait up to {Wait} for one to pass a recheck.")]
	private static partial void LogStarving(ILogger logger, string site, TimeSpan wait);

	[LoggerMessage(Level = LogLevel.Debug, Message = "Proxy {Proxy} of site {Site} is dead; checked again in {Delay}.")]
	private static partial void LogDead(ILogger logger, Proxy proxy, string site, TimeSpan delay);

	[LoggerMessage(Level = LogLevel.Debug, Message = "Proxy {Proxy} of site {Site} is alive.")]
	private static partial void LogAlive(ILogger logger, Proxy proxy, string site);

	[LoggerMessage(Level = LogLevel.Debug, Message = "The check of proxy {Proxy} of site {Site} failed.")]
	private static partial void LogCheckFailed(ILogger logger, Exception exception, Proxy proxy, string site);

	[LoggerMessage(Level = LogLevel.Error, Message = "Proxy checks of site {Site} broke off.")]
	private static partial void LogWatchFailed(ILogger logger, Exception exception, string site);
}
