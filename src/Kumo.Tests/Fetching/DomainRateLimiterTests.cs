using Kumo.Abstractions.Http;
using Kumo.Fetching;
using Kumo.Pages.Html;
using Microsoft.Extensions.Time.Testing;

namespace Kumo.Tests.Fetching;

public sealed class DomainRateLimiterTests
{
	private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Concurrency_is_limited_per_host()
	{
		using var limiter = Limiter(new() { MaxConcurrencyPerHost = 2, MinDelay = TimeSpan.Zero });

		var first = await limiter.AcquireAsync(Get("https://a.test/1"), Token);
		using var second = await limiter.AcquireAsync(Get("https://a.test/2"), Token);
		var third = limiter.AcquireAsync(Get("https://a.test/3"), Token).AsTask();
		using var otherHost = await limiter.AcquireAsync(Get("https://b.test/1"), Token);

		await Task.Delay(20, Token);
		Assert.False(third.IsCompleted);

		first.Dispose();
		(await third).Dispose();
	}

	[Fact]
	public async Task Starts_are_spaced_by_the_min_delay()
	{
		using var limiter = Limiter(new() { MaxConcurrencyPerHost = 5, MinDelay = TimeSpan.FromSeconds(2) });

		(await limiter.AcquireAsync(Get("https://a.test/1"), Token)).Dispose();
		var second = limiter.AcquireAsync(Get("https://a.test/2"), Token).AsTask();

		await Task.Delay(20, Token);
		Assert.False(second.IsCompleted);
		_time.Advance(TimeSpan.FromSeconds(2));
		(await second).Dispose();
	}

	[Fact]
	public async Task Block_pauses_the_host_and_the_pause_grows()
	{
		using var limiter = Limiter(new()
		{
			MinDelay = TimeSpan.Zero,
			BlockedPause = TimeSpan.FromSeconds(30),
			MaxBlockedPause = TimeSpan.FromMinutes(10),
		});
		var request = Get("https://a.test/1");

		limiter.Report(request, ResponseVerdict.Blocked("captcha"));
		await AssertWaitsAsync(limiter, request, TimeSpan.FromSeconds(30));

		limiter.Report(request, ResponseVerdict.Blocked("captcha"));
		await AssertWaitsAsync(limiter, request, TimeSpan.FromSeconds(60));

		limiter.Report(request, ResponseVerdict.Accept);
		limiter.Report(request, ResponseVerdict.Blocked("captcha"));
		await AssertWaitsAsync(limiter, request, TimeSpan.FromSeconds(30));
	}

	[Fact]
	public async Task Retry_after_sets_the_pause()
	{
		using var limiter = Limiter(new() { MinDelay = TimeSpan.Zero });
		var request = Get("https://a.test/1");

		limiter.Report(request, ResponseVerdict.Blocked("HTTP 429") with { RetryAfter = TimeSpan.FromSeconds(5) });

		await AssertWaitsAsync(limiter, request, TimeSpan.FromSeconds(5));
	}

	private DomainRateLimiter Limiter(DomainRateLimiterOptions options) => new(options, _time);

	private async Task AssertWaitsAsync(DomainRateLimiter limiter, Request request, TimeSpan pause)
	{
		var acquire = limiter.AcquireAsync(request, Token).AsTask();

		_time.Advance(pause - TimeSpan.FromSeconds(1));
		await Task.Delay(20, Token);
		Assert.False(acquire.IsCompleted);

		_time.Advance(TimeSpan.FromSeconds(1));
		(await acquire).Dispose();
	}

	private static Request Get(string url) => Request.Get<TestPage>(url);

	private sealed class TestPage : HtmlPage;
}
