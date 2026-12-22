using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Pages.Html;

namespace Kumo.Tests.Fetching;

public sealed class RetryStrategyTests
{
	private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

	private readonly SiteOptions _site = new("shop") { MaxAttempts = 3, MaxBlocked = 2, RetryBaseDelay = TimeSpan.FromSeconds(2) };

	[Fact]
	public void Retry_gives_up_after_max_attempts()
	{
		var strategy = new FixedJitter(_site);

		Assert.Equal(Now.AddSeconds(4), strategy.NextAttempt(Request(attempts: 2), ResponseVerdict.Retry("x"), Now));
		Assert.Null(strategy.NextAttempt(Request(attempts: 3), ResponseVerdict.Retry("x"), Now));
	}

	[Fact]
	public void Block_counts_blocks_not_attempts_and_takes_retry_after()
	{
		var strategy = new FixedJitter(_site);
		var blocked = ResponseVerdict.Blocked("403") with { RetryAfter = TimeSpan.FromSeconds(5) };

		Assert.Equal(Now.AddSeconds(5), strategy.NextAttempt(Request(attempts: 99, blocks: 0), blocked, Now));
		Assert.Null(strategy.NextAttempt(Request(attempts: 0, blocks: 1), blocked, Now));
	}

	[Fact]
	public void Only_retry_and_block_are_retried()
		=> Assert.Throws<ArgumentException>(() => new FixedJitter(_site).NextAttempt(Request(), ResponseVerdict.Accept, Now));

	[Fact]
	public void Backoff_grows_is_capped_and_yields_to_retry_after()
	{
		var site = new SiteOptions("s") { RetryBaseDelay = TimeSpan.FromSeconds(2), RetryMaxDelay = TimeSpan.FromMinutes(1) };

		Assert.Equal(TimeSpan.FromSeconds(2), ExponentialRetryStrategy.Backoff(site, 1, null, 0.5));
		Assert.Equal(TimeSpan.FromSeconds(8), ExponentialRetryStrategy.Backoff(site, 3, null, 0.5));
		Assert.Equal(TimeSpan.FromMinutes(1), ExponentialRetryStrategy.Backoff(site, 20, null, 0.5));
		Assert.Equal(TimeSpan.FromSeconds(1.6), ExponentialRetryStrategy.Backoff(site, 1, null, 0));
		Assert.Equal(TimeSpan.FromSeconds(2.4), ExponentialRetryStrategy.Backoff(site, 1, null, 1));
		Assert.Equal(TimeSpan.FromSeconds(7), ExponentialRetryStrategy.Backoff(site, 5, TimeSpan.FromSeconds(7), 0.5));
	}

	private static QueuedRequest Request(int attempts = 1, int blocks = 0)
		=> new(1, "shop", Kumo.Abstractions.Http.Request.Get<TestPage>("https://shop.test/1"), "fp",
			RequestStatus.Leased, attempts, blocks, 0, Now, Now.AddMinutes(1), null, null);

	private sealed class FixedJitter(SiteOptions site) : ExponentialRetryStrategy(site)
	{
		protected override double Jitter() => 0.5;
	}

	private sealed class TestPage : HtmlPage;
}
