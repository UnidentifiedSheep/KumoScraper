using Kumo.Abstractions.Http;
using Kumo.Fetching;
using Kumo.Pages.Html;
using Kumo.Rotation;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Kumo.Tests.Fetching;

public sealed class DomainRateLimiterTests
{
	private static readonly Proxy A = new(new Uri("http://10.0.0.1:8080"));
	private static readonly Proxy B = new(new Uri("http://10.0.0.2:8080"));

	private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
	private readonly HostThrottles _hosts = new();

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Concurrency_is_limited_per_host()
	{
		var limiter = Limiter(new() { MaxConcurrencyPerHost = 2, MinDelay = TimeSpan.Zero });

		var first = await limiter.AcquireAsync(Get("https://a.test/1"), FetchContext.Direct, Token);
		using var second = await limiter.AcquireAsync(Get("https://a.test/2"), FetchContext.Direct, Token);
		var third = limiter.AcquireAsync(Get("https://a.test/3"), FetchContext.Direct, Token).AsTask();
		using var otherHost = await limiter.AcquireAsync(Get("https://b.test/1"), FetchContext.Direct, Token);

		await Task.Delay(20, Token);
		Assert.False(third.IsCompleted);

		first.Dispose();
		(await third).Dispose();
	}

	[Fact]
	public async Task A_cancelled_wait_gives_its_turn_back()
	{
		var limiter = Limiter(new() { MaxConcurrencyPerHost = 1, MinDelay = TimeSpan.Zero });
		var first = await limiter.AcquireAsync(Get("https://a.test/1"), FetchContext.Direct, Token);
		using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

		var waiting = limiter.AcquireAsync(Get("https://a.test/2"), FetchContext.Direct, cancel.Token).AsTask();
		await cancel.CancelAsync();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
		first.Dispose();

		(await limiter.AcquireAsync(Get("https://a.test/3"), FetchContext.Direct, Token).AsTask().WaitAsync(TimeSpan.FromSeconds(5), Token)).Dispose();
	}

	[Fact]
	public async Task Starts_are_spaced_by_the_defaults()
	{
		var limiter = Limiter(new() { MaxConcurrencyPerHost = 5, MinDelay = TimeSpan.FromSeconds(2), Jitter = 0 });

		(await limiter.AcquireAsync(Get("https://a.test/1"), FetchContext.Direct, Token)).Dispose();

		await AssertWaitsAsync(limiter, Get("https://a.test/2"), FetchContext.Direct, TimeSpan.FromSeconds(2));
	}

	[Fact]
	public async Task A_site_rate_wins_over_the_defaults()
	{
		var site = new SiteOptions("shop") { HostRate = Rate.Every(TimeSpan.FromSeconds(3)).WithJitter(0) };
		var limiter = Limiter(new() { MinDelay = TimeSpan.Zero }, site);

		(await limiter.AcquireAsync(Get("https://a.test/1"), FetchContext.Direct, Token)).Dispose();

		await AssertWaitsAsync(limiter, Get("https://a.test/2"), FetchContext.Direct, TimeSpan.FromSeconds(3));
	}

	[Fact]
	public async Task Sites_that_share_a_host_get_the_strictest_limits()
	{
		var fast = Limiter(new() { MinDelay = TimeSpan.Zero }, new SiteOptions("fast") { HostRate = Rate.Every(TimeSpan.FromSeconds(1)).WithJitter(0), HostConcurrency = 5 });
		var slow = Limiter(new() { MinDelay = TimeSpan.Zero }, new SiteOptions("slow") { HostRate = Rate.Every(TimeSpan.FromSeconds(4)).WithJitter(0), HostConcurrency = 1 });

		(await slow.AcquireAsync(Get("https://a.test/1"), FetchContext.Direct, Token)).Dispose();

		await AssertWaitsAsync(fast, Get("https://a.test/2"), FetchContext.Direct, TimeSpan.FromSeconds(4));
		using var held = await fast.AcquireAsync(Get("https://b.test/1"), FetchContext.Direct, Token);
		_time.Advance(TimeSpan.FromSeconds(4));
		var second = fast.AcquireAsync(Get("https://a.test/3"), FetchContext.Direct, Token).AsTask();
		Assert.True(second.IsCompleted);
		using (await second)
		{
			_time.Advance(TimeSpan.FromSeconds(4));
			var third = fast.AcquireAsync(Get("https://a.test/4"), FetchContext.Direct, Token).AsTask();
			await Task.Delay(20, Token);
			Assert.False(third.IsCompleted);
		}
	}

	[Fact]
	public async Task Each_proxy_keeps_its_own_pace_on_a_host()
	{
		var site = new SiteOptions("shop") { ProxyRate = Rate.Every(TimeSpan.FromSeconds(2)).WithJitter(0) };
		var limiter = Limiter(new() { MaxConcurrencyPerHost = 5, MinDelay = TimeSpan.Zero }, site);

		(await limiter.AcquireAsync(Get("https://a.test/1"), new FetchContext(A), Token)).Dispose();
		(await limiter.AcquireAsync(Get("https://a.test/2"), new FetchContext(B), Token)).Dispose();

		await AssertWaitsAsync(limiter, Get("https://a.test/3"), new FetchContext(A), TimeSpan.FromSeconds(2));
	}

	[Fact]
	public async Task A_block_through_a_proxy_pauses_that_proxy_only()
	{
		var limiter = Limiter(new() { MinDelay = TimeSpan.Zero, BlockedPause = TimeSpan.FromSeconds(30) });
		var request = Get("https://a.test/1");

		limiter.Report(request, new FetchContext(A), ResponseVerdict.Blocked("captcha"));

		(await limiter.AcquireAsync(request, new FetchContext(B), Token)).Dispose();
		(await limiter.AcquireAsync(request, FetchContext.Direct, Token)).Dispose();
		await AssertWaitsAsync(limiter, request, new FetchContext(A), TimeSpan.FromSeconds(30));
	}

	[Fact]
	public async Task A_block_without_a_proxy_pauses_the_host_and_the_pause_grows()
	{
		var limiter = Limiter(new()
		{
			MinDelay = TimeSpan.Zero,
			BlockedPause = TimeSpan.FromSeconds(30),
			MaxBlockedPause = TimeSpan.FromMinutes(10),
		});
		var request = Get("https://a.test/1");

		limiter.Report(request, FetchContext.Direct, ResponseVerdict.Blocked("captcha"));
		await AssertWaitsAsync(limiter, request, new FetchContext(A), TimeSpan.FromSeconds(30));

		limiter.Report(request, FetchContext.Direct, ResponseVerdict.Blocked("captcha"));
		await AssertWaitsAsync(limiter, request, FetchContext.Direct, TimeSpan.FromSeconds(60));

		limiter.Report(request, FetchContext.Direct, ResponseVerdict.Accept);
		limiter.Report(request, FetchContext.Direct, ResponseVerdict.Blocked("captcha"));
		await AssertWaitsAsync(limiter, request, FetchContext.Direct, TimeSpan.FromSeconds(30));
	}

	[Fact]
	public async Task Retry_after_sets_the_pause()
	{
		var limiter = Limiter(new() { MinDelay = TimeSpan.Zero });
		var request = Get("https://a.test/1");

		limiter.Report(request, FetchContext.Direct, ResponseVerdict.Blocked("HTTP 429") with { RetryAfter = TimeSpan.FromSeconds(5) });

		await AssertWaitsAsync(limiter, request, FetchContext.Direct, TimeSpan.FromSeconds(5));
	}

	[Fact]
	public void Rates_read_as_said_and_jitter_spreads_the_interval()
	{
		Assert.Equal(TimeSpan.FromMilliseconds(500), Rate.PerSecond(2).Interval);
		Assert.Equal(TimeSpan.FromSeconds(2), Rate.PerMinute(30).Interval);
		Assert.Equal(Rate.DefaultJitter, Rate.Every(TimeSpan.FromSeconds(1)).Jitter);
		Assert.Equal(TimeSpan.FromMilliseconds(900), Rate.Every(TimeSpan.FromSeconds(1)).NextInterval(0));
		Assert.Equal(TimeSpan.FromMilliseconds(1100), Rate.Every(TimeSpan.FromSeconds(1)).NextInterval(1));
		Assert.Equal(TimeSpan.FromSeconds(1), Rate.Every(TimeSpan.FromSeconds(1)).WithJitter(0).NextInterval(0.9));
		Assert.Equal(TimeSpan.FromSeconds(4), Rate.Stricter(Rate.PerSecond(1), Rate.PerMinute(15)).Interval);
		Assert.Throws<ArgumentOutOfRangeException>(() => Rate.PerSecond(0));
		Assert.Throws<ArgumentOutOfRangeException>(() => Rate.PerSecond(1).WithJitter(1.5));
		Assert.Throws<ArgumentOutOfRangeException>(() => new SiteOptions("shop") { HostConcurrency = 0 });
	}

	[Fact]
	public void A_slow_pace_keeps_no_more_workers_than_fit_into_a_lease()
	{
		var defaults = new DomainRateLimiterOptions();
		var site = new SiteOptions("shop") { Workers = 8, Timeout = TimeSpan.FromSeconds(30) };

		Assert.Equal(8, SiteFetcherFactory.Workers(site, defaults));

		site.HostRate = Rate.PerMinute(1).WithJitter(0);
		Assert.Equal(2, SiteFetcherFactory.Workers(site, defaults));

		site.HostRate = Rate.PerMinute(0.25);
		Assert.Equal(1, SiteFetcherFactory.Workers(site, defaults));
	}

	[Fact]
	public async Task Requests_through_one_proxy_are_limited_across_hosts_and_the_smallest_limit_wins()
	{
		var gates = new ProxyGates();
		var defaults = new DomainRateLimiterOptions { MaxConcurrencyPerHost = 10, MinDelay = TimeSpan.Zero };
		var loose = new DomainRateLimiter(new SiteOptions("shop") { ProxyConcurrency = 3 }, _hosts, defaults, _time, gates);
		var strict = new DomainRateLimiter(new SiteOptions("cards") { ProxyConcurrency = 1 }, _hosts, defaults, _time, gates);
		var viaA = new FetchContext(A);

		var first = await loose.AcquireAsync(Get("https://a.test/1"), viaA, Token);
		var second = strict.AcquireAsync(Get("https://b.test/1"), viaA, Token).AsTask();
		using var viaB = await loose.AcquireAsync(Get("https://a.test/2"), new FetchContext(B), Token);
		using var direct = await loose.AcquireAsync(Get("https://a.test/3"), FetchContext.Direct, Token);

		await Task.Delay(20, Token);
		Assert.False(second.IsCompleted);

		first.Dispose();
		(await second.WaitAsync(TimeSpan.FromSeconds(5), Token)).Dispose();
	}

	[Fact]
	public void An_adapting_proxy_halves_on_a_missed_answer_and_grows_back_one_at_a_time()
	{
		var gates = new ProxyGates();
		var site = new SiteOptions("shop") { ProxyConcurrency = 4, AdaptiveProxyConcurrency = true };
		var limiter = new DomainRateLimiter(site, _hosts, new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero }, _time, gates);
		var viaA = new FetchContext(A);
		var allowed = new List<int>();

		foreach (var answered in new[] { false, false, false, true, true, true, true, true })
		{
			limiter.Report(viaA, Outcome(answered));
			allowed.Add(gates.For(A.Address).Allowed);
		}

		Assert.Equal([2, 1, 1, 2, 3, 4, 4, 4], allowed);
		Assert.Throws<InvalidOperationException>(() => new SiteOptions("shop") { AdaptiveProxyConcurrency = true }.Validate());
	}

	[Fact]
	public async Task A_proxy_does_not_adapt_unless_asked()
	{
		var gates = new ProxyGates();
		var limiter = new DomainRateLimiter(new SiteOptions("shop") { ProxyConcurrency = 4 }, _hosts, new DomainRateLimiterOptions { MinDelay = TimeSpan.Zero }, _time, gates);
		(await limiter.AcquireAsync(Get("https://a.test/1"), new FetchContext(A), Token)).Dispose();

		limiter.Report(new FetchContext(A), Outcome(answered: false));

		Assert.Equal(4, gates.For(A.Address).Allowed);
	}

	[Fact]
	public async Task Workers_stop_at_what_the_proxies_take_at_once()
	{
		var site = new SiteOptions("shop") { Workers = 10 };
		await using var proxies = new RotatingProxyProvider(new Fixed([A, B]), site, _time);
		await proxies.InitializeAsync(Token);
		var defaults = new DomainRateLimiterOptions();

		Assert.Equal(10, SiteFetcherFactory.WorkersFor(site, defaults, proxies, NullLogger.Instance));

		site.ProxyConcurrency = 3;
		Assert.Equal(6, SiteFetcherFactory.WorkersFor(site, defaults, proxies, NullLogger.Instance));
		Assert.Equal(10, SiteFetcherFactory.WorkersFor(site, defaults, null, NullLogger.Instance));
		Assert.Throws<ArgumentOutOfRangeException>(() => site.ProxyConcurrency = 0);
	}

	private static FetchOutcome Outcome(bool answered)
	{
		var request = Get("https://a.test/1");
		var response = answered ? new Response { Request = request, Url = request.Url, StatusCode = 200 } : null;
		return new FetchOutcome(request, response, answered ? null : new TimeoutException("no answer"), answered ? ResponseVerdict.Accept : ResponseVerdict.Retry("timeout"));
	}

	private DomainRateLimiter Limiter(DomainRateLimiterOptions options, SiteOptions? site = null)
		=> new(site ?? new SiteOptions("shop"), _hosts, options, _time);

	private sealed class Fixed(Proxy[] proxies) : IProxyLoader<RotatingProxyProvider>
	{
		public ValueTask<IReadOnlyList<Proxy>> LoadAsync(RotationSource source, CancellationToken cancellationToken)
			=> ValueTask.FromResult<IReadOnlyList<Proxy>>(proxies);
	}

	private async Task AssertWaitsAsync(DomainRateLimiter limiter, Request request, FetchContext context, TimeSpan pause)
	{
		var acquire = limiter.AcquireAsync(request, context, Token).AsTask();

		_time.Advance(pause - TimeSpan.FromSeconds(1));
		await Task.Delay(20, Token);
		Assert.False(acquire.IsCompleted);

		_time.Advance(TimeSpan.FromSeconds(1));
		(await acquire).Dispose();
	}

	private static Request Get(string url) => Request.Get<TestPage>(url);

	private sealed class TestPage : HtmlPage;
}
