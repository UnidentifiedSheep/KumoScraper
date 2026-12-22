using System.Net;
using Kumo.Abstractions.Http;
using Kumo.Abstractions.Storage;
using static Kumo.Tests.Fetching.FakeHttp;
using ProductPage = Kumo.Tests.Fetching.FetchingBench.ProductPage;

namespace Kumo.Tests.Fetching;

public sealed class SiteFetcherPoolTests
{
	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Slow_request_holds_only_its_own_worker()
	{
		await using var bench = await FetchingBench.CreateAsync(b => b.Options.MaxConcurrency = 2);
		var gate = new TaskCompletionSource();
		bench.Http.On("https://shop.test/slow", async (request, token) =>
		{
			await gate.Task.WaitAsync(token);
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html/>"), RequestMessage = request };
		});
		await bench.EnqueueAsync(Request.Get<ProductPage>("https://shop.test/slow"));
		for (var i = 0; i < 5; i++)
		{
			bench.Http.On($"https://shop.test/p/{i}", Ok());
			await bench.EnqueueAsync(Request.Get<ProductPage>($"https://shop.test/p/{i}"));
		}

		var run = bench.Fetcher.RunUntilIdleAsync(bench.RunId, Token);

		await WaitForAsync(async () => (await bench.CountsAsync()).Done == 5);
		Assert.False(run.IsCompleted);

		gate.SetResult();
		await run;
		Assert.Equal(6, (await bench.CountsAsync()).Done);
	}

	[Fact]
	public async Task Never_more_downloads_at_once_than_workers()
	{
		await using var bench = await FetchingBench.CreateAsync(b => b.Options.MaxConcurrency = 3);
		var current = 0;
		var peak = 0;
		for (var i = 0; i < 20; i++)
		{
			bench.Http.On($"https://shop.test/p/{i}", async (request, token) =>
			{
				var now = Interlocked.Increment(ref current);
				InterlockedMax(ref peak, now);
				await Task.Delay(10, token);
				Interlocked.Decrement(ref current);
				return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html/>"), RequestMessage = request };
			});
			await bench.EnqueueAsync(Request.Get<ProductPage>($"https://shop.test/p/{i}"));
		}

		await bench.Fetcher.RunUntilIdleAsync(bench.RunId, Token);

		Assert.Equal(20, (await bench.CountsAsync()).Done);
		Assert.InRange(peak, 2, 3);
	}

	[Fact]
	public async Task Failure_of_one_request_does_not_stop_the_pool()
	{
		await using var bench = await FetchingBench.CreateAsync(b => b.Options.SetRetryStrategy<ThrowingStrategy>());
		bench.Http.On("https://shop.test/broken", Status(HttpStatusCode.ServiceUnavailable));
		await bench.EnqueueAsync(Request.Get<ProductPage>("https://shop.test/broken"));
		for (var i = 0; i < 3; i++)
		{
			bench.Http.On($"https://shop.test/p/{i}", Ok());
			await bench.EnqueueAsync(Request.Get<ProductPage>($"https://shop.test/p/{i}"));
		}

		using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
		var run = bench.Fetcher.RunUntilIdleAsync(bench.RunId, stop.Token);

		// The broken one goes back to the queue for a later attempt, so the run would not end by itself.
		await WaitForAsync(async () => (await bench.CountsAsync()) is { Done: 3, Leased: 0 });
		await stop.CancelAsync();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

		var broken = Assert.Single(await bench.Store.ListRequestsAsync(bench.RunId, bench.Options.Name, RequestStatus.Pending, 10, Token));
		Assert.Contains(nameof(InvalidOperationException), broken.LastError, StringComparison.Ordinal);
	}

	[Fact]
	public async Task Pool_waits_for_retries_that_are_not_due_yet()
	{
		await using var bench = await FetchingBench.CreateAsync();
		bench.Http.On("https://shop.test/p/1", Status(HttpStatusCode.ServiceUnavailable), Ok());
		await bench.EnqueueAsync(Request.Get<ProductPage>("https://shop.test/p/1"));

		await bench.AdvanceUntilAsync(RunAsync(bench), TimeSpan.FromSeconds(1));

		Assert.Equal(1, (await bench.CountsAsync()).Done);
		Assert.Equal(2, bench.Http.CallsTo("https://shop.test/p/1"));
	}

	private static async Task<bool> RunAsync(FetchingBench bench)
	{
		await bench.Fetcher.RunUntilIdleAsync(bench.RunId, Token);
		return true;
	}

	private static async Task WaitForAsync(Func<Task<bool>> condition)
	{
		for (var i = 0; i < 500; i++)
		{
			if (await condition())
				return;

			await Task.Delay(10, Token);
		}

		Assert.Fail("The condition did not come true in time.");
	}

	private static void InterlockedMax(ref int target, int value)
	{
		int seen;
		while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
		{
		}
	}

	private sealed class ThrowingStrategy : IRetryStrategy
	{
		public DateTimeOffset? NextAttempt(QueuedRequest request, ResponseVerdict verdict, DateTimeOffset now)
			=> throw new InvalidOperationException("bug in the strategy");
	}
}
