using System.Threading.Channels;

namespace Kumo.Workers;

/// <summary>
/// N workers that take the next item as soon as they are free, so a slow item holds only its own worker.
/// Knows nothing about what the items are: the caller says how to take them, process them and when all is done.
/// One item's failure goes to <c>onError</c> and does not stop the others.
/// </summary>
internal sealed class WorkerPool<T>(int workers, TimeSpan pollInterval, TimeProvider time)
{
	/// <param name="take">Up to n items that are ready now; an empty list when nothing is.</param>
	/// <param name="isDone">Asked when nothing is ready and nothing is in progress.</param>
	public async Task RunAsync(
		Func<int, CancellationToken, Task<IReadOnlyList<T>>> take,
		Func<T, CancellationToken, Task> process,
		Func<CancellationToken, Task<bool>> isDone,
		Action<T, Exception> onError,
		CancellationToken cancellationToken)
	{
		// No more items wait in the channel than there are workers, so a taken item starts almost at once.
		var channel = Channel.CreateBounded<T>(new BoundedChannelOptions(workers) { SingleWriter = true });
		using var busy = new Workers(workers, pollInterval, time);

		var running = Enumerable.Range(0, workers)
			.Select(_ => WorkAsync(channel.Reader, process, onError, busy.Release, cancellationToken))
			.ToArray();

		try
		{
			while (true)
			{
				var items = busy.Free > 0 ? await take(busy.Free, cancellationToken).ConfigureAwait(false) : [];

				foreach (var item in items)
				{
					busy.Take();
					await channel.Writer.WriteAsync(item, cancellationToken).ConfigureAwait(false);
				}

				if (items.Count > 0)
					continue;

				if (busy.AllFree && await isDone(cancellationToken).ConfigureAwait(false))
					return;

				await busy.WaitAsync(cancellationToken).ConfigureAwait(false);
			}
		}
		finally
		{
			channel.Writer.TryComplete();
			await Task.WhenAll(running).ConfigureAwait(false);
		}
	}

	/// <summary>Takes once and processes what it got, all at the same time.</summary>
	/// <returns>How many items were taken.</returns>
	public async Task<int> RunOnceAsync(
		Func<int, CancellationToken, Task<IReadOnlyList<T>>> take,
		Func<T, CancellationToken, Task> process,
		Action<T, Exception> onError,
		CancellationToken cancellationToken)
	{
		var items = await take(workers, cancellationToken).ConfigureAwait(false);
		await Task.WhenAll(items.Select(item => ProcessSafelyAsync(item, process, onError, cancellationToken))).ConfigureAwait(false);
		return items.Count;
	}

	private static async Task WorkAsync(
		ChannelReader<T> items,
		Func<T, CancellationToken, Task> process,
		Action<T, Exception> onError,
		Action done,
		CancellationToken cancellationToken)
	{
		await foreach (var item in items.ReadAllAsync(cancellationToken).ConfigureAwait(false))
		{
			try
			{
				await ProcessSafelyAsync(item, process, onError, cancellationToken).ConfigureAwait(false);
			}
			finally
			{
				done();
			}
		}
	}

	private static async Task ProcessSafelyAsync(
		T item,
		Func<T, CancellationToken, Task> process,
		Action<T, Exception> onError,
		CancellationToken cancellationToken)
	{
		try
		{
			await process(item, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
		{
			onError(item, e);
		}
	}

	/// <summary>How many workers are busy, and a signal when one is freed.</summary>
	private sealed class Workers(int count, TimeSpan pollInterval, TimeProvider time) : IDisposable
	{
		private readonly SemaphoreSlim _freed = new(0);
		private int _busy;

		public int Free => count - Volatile.Read(ref _busy);

		public bool AllFree => Volatile.Read(ref _busy) == 0;

		public void Take() => Interlocked.Increment(ref _busy);

		public void Release()
		{
			Interlocked.Decrement(ref _busy);
			_freed.Release();
		}

		/// <summary>Until a worker is freed or the poll interval passes (something may be ready by then).</summary>
		public async Task WaitAsync(CancellationToken cancellationToken)
		{
			using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			var signal = _freed.WaitAsync(stop.Token);
			var poll = Task.Delay(pollInterval, time, stop.Token);

			await Task.WhenAny(signal, poll).ConfigureAwait(false);
			await stop.CancelAsync().ConfigureAwait(false);
			cancellationToken.ThrowIfCancellationRequested();
		}

		public void Dispose() => _freed.Dispose();
	}
}
