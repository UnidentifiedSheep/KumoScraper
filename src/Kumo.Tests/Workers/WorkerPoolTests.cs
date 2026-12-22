using System.Collections.Concurrent;
using Kumo.Workers;
using Microsoft.Extensions.Time.Testing;

namespace Kumo.Tests.Workers;

public sealed class WorkerPoolTests
{
	private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Processes_everything_and_stops_when_done()
	{
		var source = new Source(Enumerable.Range(1, 10));
		var done = new ConcurrentBag<int>();

		await Pool(workers: 3).RunAsync(source.TakeAsync, (item, _) => Done(done, item), source.IsEmptyAsync, Fail, Token);

		Assert.Equal(Enumerable.Range(1, 10), done.Order());
	}

	[Fact]
	public async Task Takes_no_more_than_free_workers()
	{
		var source = new Source(Enumerable.Range(1, 10));
		var current = 0;
		var peak = 0;

		await Pool(workers: 3).RunAsync(source.TakeAsync, async (_, token) =>
		{
			var now = Interlocked.Increment(ref current);
			lock (source)
				peak = Math.Max(peak, now);

			await Task.Delay(5, token);
			Interlocked.Decrement(ref current);
		}, source.IsEmptyAsync, Fail, Token);

		Assert.InRange(peak, 1, 3);
		Assert.All(source.Asked, n => Assert.InRange(n, 1, 3));
	}

	[Fact]
	public async Task One_failure_does_not_stop_the_others()
	{
		var source = new Source(Enumerable.Range(1, 5));
		var done = new ConcurrentBag<int>();
		var failed = new ConcurrentBag<int>();

		await Pool(workers: 2).RunAsync(
			source.TakeAsync,
			(item, _) => item == 3 ? throw new InvalidOperationException("bug") : Done(done, item),
			source.IsEmptyAsync,
			(item, _) => failed.Add(item),
			Token);

		Assert.Equal([1, 2, 4, 5], done.Order());
		Assert.Equal([3], failed);
	}

	[Fact]
	public async Task Waits_for_items_that_are_not_ready_yet()
	{
		var source = new Source([1]);
		var done = new ConcurrentBag<int>();
		var finished = false;

		var run = Pool(workers: 2).RunAsync(
			source.TakeAsync,
			(item, _) => Done(done, item),
			_ => Task.FromResult(finished),
			Fail,
			Token);

		await WaitForAsync(() => done.Count == 1);
		source.Add(2);

		// Finished only once 2 is done: the pool may ask before it takes 2, and would rightly stop.
		while (done.Count < 2)
		{
			_time.Advance(TimeSpan.FromSeconds(1));
			await Task.Delay(5, Token);
		}

		finished = true;
		while (!run.IsCompleted)
		{
			_time.Advance(TimeSpan.FromSeconds(1));
			await Task.Delay(5, Token);
		}

		await run;
		Assert.Equal([1, 2], done.Order());
	}

	private WorkerPool<int> Pool(int workers) => new(workers, TimeSpan.FromSeconds(1), _time);

	private static Task Done(ConcurrentBag<int> done, int item)
	{
		done.Add(item);
		return Task.CompletedTask;
	}

	private static void Fail(int item, Exception exception) => Assert.Fail($"{item}: {exception}");

	private static async Task WaitForAsync(Func<bool> condition)
	{
		for (var i = 0; i < 500 && !condition(); i++)
			await Task.Delay(10, Token);

		Assert.True(condition());
	}

	private sealed class Source(IEnumerable<int> items)
	{
		private readonly Queue<int> _items = new(items);

		public ConcurrentQueue<int> Asked { get; } = new();

		public void Add(int item)
		{
			lock (_items)
				_items.Enqueue(item);
		}

		public Task<IReadOnlyList<int>> TakeAsync(int count, CancellationToken cancellationToken)
		{
			Asked.Enqueue(count);
			lock (_items)
			{
				IReadOnlyList<int> taken = [.. Enumerable.Range(0, Math.Min(count, _items.Count)).Select(_ => _items.Dequeue())];
				return Task.FromResult(taken);
			}
		}

		public Task<bool> IsEmptyAsync(CancellationToken cancellationToken)
		{
			lock (_items)
				return Task.FromResult(_items.Count == 0);
		}
	}
}
