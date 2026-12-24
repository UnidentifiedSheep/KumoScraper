using System.Collections.Concurrent;
using System.Net;
using Kumo.Abstractions.Http;
using Kumo.Fetching;
using Kumo.Pages.Html;
using Kumo.Rotation;
using Kumo.Tests.Fetching;
using Microsoft.Extensions.Time.Testing;
using static Kumo.Tests.Fetching.FakeHttp;

namespace Kumo.Tests.Rotation;

public sealed class ProxyCheckTests
{
	private static readonly Proxy A = new(new Uri("http://10.0.0.1:8080"));
	private static readonly Proxy B = new(new Uri("http://10.0.0.2:8080"));
	private static readonly Proxy C = new(new Uri("http://10.0.0.3:8080"));

	private readonly FakeTimeProvider _time = new();
	private readonly Checker _checker;

	public ProxyCheckTests() => _checker = new Checker(_time);

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task A_run_starts_with_the_first_live_proxy_and_the_rest_join_when_they_pass()
	{
		_checker.Says(A, true);
		var b = _checker.Waits(B);
		await using var provider = Create(A, B);

		await provider.InitializeAsync(Token);

		Assert.Equal([A, A, A], await NextAsync(provider, 3));
		b.SetResult(true);
		await UntilAsync(async () => (await NextAsync(provider, 2)).Contains(B));
	}

	[Fact]
	public async Task A_run_with_no_live_proxy_fails_at_the_start()
	{
		_checker.Says(A, false).Fails(B);
		await using var provider = Create(A, B);

		var e = await Assert.ThrowsAsync<NoLiveProxyException>(() => provider.InitializeAsync(Token).AsTask());

		Assert.Equal("shop", e.Site);
		Assert.Contains("none of its 2", e.Message, StringComparison.Ordinal);
	}

	[Fact]
	public async Task A_proxy_that_gave_no_response_is_checked_again_and_comes_back_when_it_passes()
	{
		_checker.Says(A, true).Says(B, true);
		await using var provider = Create(A, B);
		await provider.InitializeAsync(Token);
		var again = _checker.Waits(A);

		provider.Report(A, Outcome(response: false, ResponseVerdictKind.Retry));

		Assert.Equal([B, B, B], await NextAsync(provider, 3));
		again.SetResult(true);
		await UntilAsync(async () => (await NextAsync(provider, 2)).Contains(A));
		Assert.Equal(2, _checker.ChecksOf(A));
	}

	[Fact]
	public async Task A_blocked_proxy_rests_without_a_check()
	{
		_checker.Says(A, true).Says(B, true);
		await using var provider = Create(A, B);
		await provider.InitializeAsync(Token);

		provider.Report(A, Outcome(response: true, ResponseVerdictKind.Blocked));

		Assert.Equal([B, B], await NextAsync(provider, 2));
		Assert.Equal(1, _checker.ChecksOf(A));
	}

	[Fact]
	public async Task A_dead_proxy_is_checked_again_after_doubling_waits_and_joins_when_alive()
	{
		_checker.Says(A, true).Says(C, false, false, true);
		await using var provider = Create(A, C);
		await provider.InitializeAsync(Token);

		await AdvanceUntilAsync(() => _checker.ChecksOf(C) == 3);

		var times = _checker.TimesOf(C);
		Assert.InRange(times[1] - times[0], TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1) + Step);
		Assert.InRange(times[2] - times[1], TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(2) + Step);
		await UntilAsync(async () => (await NextAsync(provider, 2)).Contains(C));
	}

	[Fact]
	public async Task When_the_last_live_proxy_fails_its_check_again_there_is_no_proxy()
	{
		_checker.Says(A, true).Says(B, false);
		await using var provider = Create(A, B);
		await provider.InitializeAsync(Token);
		var again = _checker.Waits(A);
		provider.Report(A, Outcome(response: false, ResponseVerdictKind.Retry));

		var next = provider.GetProxyAsync(Get(), Token).AsTask();
		await Task.Delay(50, Token);
		Assert.False(next.IsCompleted);
		again.SetResult(false);

		await Assert.ThrowsAsync<NoLiveProxyException>(() => next);
	}

	[Fact]
	public async Task With_no_live_proxy_requests_wait_and_dead_ones_are_rechecked_at_once()
	{
		_checker.Says(A, true, false).Says(B, false, false, true);
		await using var provider = Create([A, B], o => o.WaitForLive = TimeSpan.FromMinutes(10));
		await provider.InitializeAsync(Token);
		await AdvanceUntilAsync(() => _checker.ChecksOf(B) == 2);
		var lastCheck = _time.GetUtcNow();

		provider.Report(A, Outcome(response: false, ResponseVerdictKind.Retry));
		var next = provider.GetProxyAsync(Get(), Token).AsTask();
		await AdvanceUntilAsync(() => next.IsCompleted);

		// Without the hurry the next check of B would be two minutes after its last.
		Assert.Equal(B, await next);
		Assert.InRange(_time.GetUtcNow() - lastCheck, TimeSpan.Zero, TimeSpan.FromMinutes(1) + Step);
		Assert.Equal(3, _checker.ChecksOf(B));
	}

	[Fact]
	public async Task With_no_proxy_back_in_time_the_wait_ends_in_failure_after_rechecks_every_minute()
	{
		_checker.Says(A, false);
		await using var provider = Create(A, o => o.WaitForLive = TimeSpan.FromMinutes(3));
		var started = _time.GetUtcNow();

		var start = provider.InitializeAsync(Token).AsTask();
		await AdvanceUntilAsync(() => start.IsCompleted);

		await Assert.ThrowsAsync<NoLiveProxyException>(() => start);
		Assert.InRange(_time.GetUtcNow() - started, TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(3) + Step);
		Assert.InRange(_checker.ChecksOf(A), 3, 5);
	}

	[Fact]
	public async Task A_check_that_takes_too_long_counts_as_dead()
	{
		_checker.Hangs(A);
		await using var provider = Create(A, o => o.Timeout = TimeSpan.FromSeconds(30));
		var started = _time.GetUtcNow();

		var start = provider.InitializeAsync(Token).AsTask();
		await AdvanceUntilAsync(() => start.IsCompleted);

		await Assert.ThrowsAsync<NoLiveProxyException>(() => start);
		Assert.InRange(_time.GetUtcNow() - started, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30) + Step);
	}

	[Fact]
	public async Task No_more_checks_run_at_once_than_allowed()
	{
		var answers = new[] { _checker.Waits(A), _checker.Waits(B), _checker.Waits(C) };
		await using var provider = Create([A, B, C], o => o.Concurrency = 2);

		var start = provider.InitializeAsync(Token).AsTask();
		await UntilAsync(() => Task.FromResult(_checker.Checks == 2));
		await Task.Delay(50, Token);
		Assert.Equal(2, _checker.Checks);

		foreach (var answer in answers)
			answer.SetResult(true);

		await start;
		Assert.Equal(2, _checker.MostAtOnce);
	}

	[Theory]
	[InlineData(HttpStatusCode.OK, true)]
	[InlineData(HttpStatusCode.Forbidden, true)]
	[InlineData(HttpStatusCode.NotFound, true)]
	[InlineData(HttpStatusCode.ProxyAuthenticationRequired, false)]
	[InlineData(HttpStatusCode.BadGateway, false)]
	[InlineData(HttpStatusCode.ServiceUnavailable, false)]
	public async Task Http_check_takes_any_answer_but_407_and_5xx(HttpStatusCode status, bool alive)
	{
		var http = new FakeHttp().On("https://check.test/", Status(status));
		using var client = new HttpClient(http);
		var site = new SiteOptions("shop");
		site.Headers["X-Site"] = "shop";
		var checker = new HttpProxyChecker(new Uri("https://check.test/"), new SiteHttp(new HttpFetcher(client, site, TimeProvider.System), new OneAgent()));

		Assert.Equal(alive, await checker.IsAliveAsync(A, Token));
		var sent = Assert.Single(http.Requests);
		Assert.Equal(("agent", "shop"), (sent.Headers.UserAgent.ToString(), sent.Headers.GetValues("X-Site").Single()));
	}

	private static TimeSpan Step => TimeSpan.FromSeconds(5);

	private sealed class OneAgent : IUserAgentProvider
	{
		public ValueTask InitializeAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

		public ValueTask<string> GetUserAgentAsync(Request request, CancellationToken cancellationToken) => ValueTask.FromResult("agent");
	}

	private RotatingProxyProvider Create(Proxy proxy, Action<ProxyCheckOptions>? configure = null) => Create([proxy], configure);

	private RotatingProxyProvider Create(params Proxy[] proxies) => Create(proxies, null);

	// Failing at once unless a test waits: a fake clock never ends the wait by itself.
	private RotatingProxyProvider Create(Proxy[] proxies, Action<ProxyCheckOptions>? configure)
		=> new(
			new Fixed(proxies),
			new SiteOptions("shop").CheckProxies<Checker>(o =>
			{
				o.WaitForLive = TimeSpan.Zero;
				configure?.Invoke(o);
			}),
			_time,
			_checker);

	private static async Task<IReadOnlyList<Proxy>> NextAsync(RotatingProxyProvider provider, int count)
	{
		var proxies = new List<Proxy>();
		for (var i = 0; i < count; i++)
			proxies.Add(await provider.GetProxyAsync(Get(), Token));

		return proxies;
	}

	private static async Task UntilAsync(Func<Task<bool>> condition)
	{
		for (var i = 0; !await condition(); i++)
		{
			Assert.True(i < 500, "The condition was not met in time.");
			await Task.Delay(10, Token);
		}
	}

	// In small steps, with a moment between them for the checks the timers start.
	private async Task AdvanceUntilAsync(Func<bool> condition)
	{
		for (var i = 0; !condition(); i++)
		{
			Assert.True(i < 500, "The condition was not met in time.");
			_time.Advance(Step);
			await Task.Delay(5, Token);
		}
	}

	private static Request Get() => Request.Get<TestPage>("https://shop.test/a");

	private static FetchOutcome Outcome(bool response, ResponseVerdictKind kind)
	{
		var request = Get();
		var answer = response
			? new Response
			{
				Request = request,
				Url = request.Url,
				StatusCode = 403,
				Headers = new Dictionary<string, string>(),
				Body = Array.Empty<byte>(),
				FetchedAt = DateTimeOffset.UnixEpoch,
			}
			: null;
		return new FetchOutcome(request, answer, response ? null : new HttpRequestException("connection refused"), new ResponseVerdict(kind));
	}

	private sealed class Fixed(Proxy[] proxies) : IProxyLoader<RotatingProxyProvider>
	{
		public ValueTask<IReadOnlyList<Proxy>> LoadAsync(RotationSource source, CancellationToken cancellationToken)
			=> ValueTask.FromResult<IReadOnlyList<Proxy>>(proxies);
	}

	// Answers in the order given; the last one repeats.
	private sealed class Checker(TimeProvider time) : IProxyChecker
	{
		private readonly ConcurrentDictionary<Proxy, ConcurrentQueue<Func<CancellationToken, Task<bool>>>> _answers = new();
		private readonly ConcurrentDictionary<Proxy, Func<CancellationToken, Task<bool>>> _last = new();
		private readonly ConcurrentQueue<(Proxy Proxy, DateTimeOffset At)> _checked = new();
		private int _atOnce;
		private int _mostAtOnce;

		public int Checks => _checked.Count;

		public int MostAtOnce => Volatile.Read(ref _mostAtOnce);

		public int ChecksOf(Proxy proxy) => _checked.Count(c => c.Proxy == proxy);

		public IReadOnlyList<DateTimeOffset> TimesOf(Proxy proxy) => [.. _checked.Where(c => c.Proxy == proxy).Select(c => c.At)];

		public Checker Says(Proxy proxy, params bool[] answers)
		{
			foreach (var answer in answers)
				Add(proxy, _ => Task.FromResult(answer));

			return this;
		}

		public Checker Fails(Proxy proxy)
		{
			Add(proxy, _ => Task.FromException<bool>(new HttpRequestException("connection refused")));
			return this;
		}

		public TaskCompletionSource<bool> Waits(Proxy proxy)
		{
			var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
			Add(proxy, token => answer.Task.WaitAsync(token));
			return answer;
		}

		public void Hangs(Proxy proxy)
			=> Add(proxy, async token =>
			{
				await Task.Delay(Timeout.Infinite, token);
				return true;
			});

		public async ValueTask<bool> IsAliveAsync(Proxy proxy, CancellationToken cancellationToken)
		{
			_checked.Enqueue((proxy, time.GetUtcNow()));
			var atOnce = Interlocked.Increment(ref _atOnce);
			InterlockedMax(ref _mostAtOnce, atOnce);
			try
			{
				var answer = _answers.GetOrAdd(proxy, _ => new()).TryDequeue(out var next) ? _last[proxy] = next : _last[proxy];
				return await answer(cancellationToken);
			}
			finally
			{
				Interlocked.Decrement(ref _atOnce);
			}
		}

		private static void InterlockedMax(ref int target, int value)
		{
			int seen;
			while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
			{
			}
		}

		private void Add(Proxy proxy, Func<CancellationToken, Task<bool>> answer) => _answers.GetOrAdd(proxy, _ => new()).Enqueue(answer);
	}

	private sealed class TestPage : HtmlPage;
}
