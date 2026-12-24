using System.Threading.Channels;
using Kumo.Abstractions.Failures;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Processing;
using Kumo.Abstractions.Storage;
using Kumo.Failures;
using Kumo.Fetching.Verdicts;
using Kumo.Pipelines;
using Kumo.Running;
using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Fetching;

/// <summary>What batched direct sinks need to commit and to decide on their failures.</summary>
internal sealed record DirectContext(IKumoStore Store, FailurePolicy Failures, TimeProvider Time, TimeSpan Poll);

/// <summary>A page handed to a batched direct sink: its request stays leased until the batch is committed.</summary>
internal sealed record DirectPage(Page Page, ItemOrigin Origin, QueuedRequest Request, string Stage, NewJournalEntry Entry);

internal interface IDirectSink : IAsyncDisposable
{
	SinkStep Step { get; }

	IEnumerable<ICompletingConsumer> Writers { get; }

	bool Batches { get; }

	Task AddWritersAsync(IServiceProvider services);

	Task WriteAsync(Page page, ItemOrigin origin, CancellationToken cancellationToken);

	ValueTask HandOverAsync(DirectPage page, CancellationToken cancellationToken);

	Task RunAsync(Guid runId, CancellationToken cancellationToken);
}

/// <summary>At most <see cref="StepDefinition.Parallelism"/> writes at once, each by a writer of its own; with a batch, pages wait in a bounded buffer.</summary>
internal sealed class DirectSink<TPage>(SinkStep step, DirectContext context) : IDirectSink
	where TPage : Page
{
	private readonly List<Writer> _writers = [];
	private readonly Channel<Writer> _free = Channel.CreateUnbounded<Writer>();

	// Full, it holds the fetchers back: a slow sink slows the fetching instead of filling memory.
	private readonly Channel<DirectPage> _buffer = Channel.CreateBounded<DirectPage>(
		new BoundedChannelOptions(Math.Max(1, step.BatchSize * step.Parallelism)) { FullMode = BoundedChannelFullMode.Wait });

	public SinkStep Step => step;

	public IEnumerable<ICompletingConsumer> Writers => _writers;

	public bool Batches => step.BatchSize > 1;

	/// <summary>Each from its own DI scope, like the workers of a journal step.</summary>
	public async Task AddWritersAsync(IServiceProvider services)
	{
		for (var index = 0; index < step.Parallelism; index++)
		{
			var scope = services.CreateAsyncScope();
			try
			{
				var writer = new Writer((ISink<TPage>)step.CreateSink(scope.ServiceProvider), step.OwnsSink, scope);
				_writers.Add(writer);
				_free.Writer.TryWrite(writer);
			}
			catch
			{
				await scope.DisposeAsync().ConfigureAwait(false);
				throw;
			}
		}
	}

	public Task WriteAsync(Page page, ItemOrigin origin, CancellationToken cancellationToken)
		=> WriteAsync([new SinkItem<TPage>((TPage)page, origin)], cancellationToken);

	public ValueTask HandOverAsync(DirectPage page, CancellationToken cancellationToken) => _buffer.Writer.WriteAsync(page, cancellationToken);

	/// <summary>Until cancelled; what is still buffered then gives its leases back.</summary>
	public async Task RunAsync(Guid runId, CancellationToken cancellationToken)
	{
		if (!Batches)
			return;

		try
		{
			await Task.WhenAll(Enumerable.Range(0, step.Parallelism).Select(_ => FlushLoopAsync(runId, cancellationToken))).ConfigureAwait(false);
		}
		finally
		{
			var left = new List<DirectPage>();
			while (_buffer.Reader.TryRead(out var page))
				left.Add(page);

			await ReleaseAsync(runId, left).ConfigureAwait(false);
		}
	}

	public async ValueTask DisposeAsync()
	{
		while (_buffer.Reader.TryRead(out var page))
			page.Page.Dispose();

		foreach (var writer in _writers)
			await writer.DisposeAsync().ConfigureAwait(false);
	}

	private async Task WriteAsync(IReadOnlyList<SinkItem<TPage>> items, CancellationToken cancellationToken)
	{
		var writer = await _free.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			await writer.Target.WriteAsync(items, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
		{
			throw new DirectSinkException(step.Name, e);
		}
		finally
		{
			_free.Writer.TryWrite(writer);
		}
	}

	private async Task FlushLoopAsync(Guid runId, CancellationToken cancellationToken)
	{
		while (true)
		{
			var batch = new List<DirectPage> { await _buffer.Reader.ReadAsync(cancellationToken).ConfigureAwait(false) };
			try
			{
				await FillAsync(batch, cancellationToken).ConfigureAwait(false);
				await FlushAsync(runId, batch, cancellationToken).ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				await ReleaseAsync(runId, batch).ConfigureAwait(false);
				throw;
			}
			finally
			{
				foreach (var page in batch)
					page.Page.Dispose();
			}
		}
	}

	// Up to a batch, but no longer than a poll interval after the first page.
	private async Task FillAsync(List<DirectPage> batch, CancellationToken cancellationToken)
	{
		var until = context.Time.GetUtcNow() + context.Poll;
		while (batch.Count < step.BatchSize)
		{
			if (_buffer.Reader.TryRead(out var next))
			{
				batch.Add(next);
				continue;
			}

			var left = until - context.Time.GetUtcNow();
			if (left <= TimeSpan.Zero)
				return;

			try
			{
				await _buffer.Reader.WaitToReadAsync(cancellationToken).AsTask().WaitAsync(left, context.Time, cancellationToken).ConfigureAwait(false);
			}
			catch (TimeoutException)
			{
				return;
			}
		}
	}

	private async Task FlushAsync(Guid runId, List<DirectPage> batch, CancellationToken cancellationToken)
	{
		try
		{
			await WriteAsync([.. batch.Select(p => new SinkItem<TPage>((TPage)p.Page, p.Origin))], cancellationToken).ConfigureAwait(false);
			await CommitAsync(runId, batch).ConfigureAwait(false);
		}
		catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
		{
			var error = e is DirectSinkException { InnerException: { } inner } ? inner : e;
			var decision = await DecideAsync(runId, batch, error).ConfigureAwait(false);
			switch (decision.Action)
			{
				case FailureAction.Retry:
					await RequeueAsync(runId, batch, decision.Delay, error).ConfigureAwait(false);
					break;

				// One bad page must not take the rest of the batch with it.
				case FailureAction.Skip when batch.Count > 1:
					foreach (var page in batch)
						await FlushAsync(runId, [page], cancellationToken).ConfigureAwait(false);

					break;
				case FailureAction.Skip:
					await FailAsync(runId, batch[0], error).ConfigureAwait(false);
					break;

				// The run stops; its leases go back when this loop is cancelled.
				default:
					await ReleaseAsync(runId, batch).ConfigureAwait(false);
					break;
			}
		}
	}

	private Task<FailureDecision> DecideAsync(Guid runId, List<DirectPage> batch, Exception error)
		=> context.Failures.DecideAsync(
			FailureKind.Entry,
			StageRole.Sink,
			step.Name,
			runId,
			error,
			batch.Max(p => p.Request.Errors) + 1,
			request: batch[0].Request,
			items: batch.Count);

	// Written, so a stop must not cancel the commit: the pages would only be fetched and written again.
	private Task CommitAsync(Guid runId, List<DirectPage> batch)
		=> context.Store.RunAsync(
			runId,
			async tx =>
			{
				foreach (var page in batch)
				{
					await tx.AppendAsync(page.Stage, [page.Entry], CancellationToken.None).ConfigureAwait(false);
					await tx.CompleteAsync(page.Request.Id, CancellationToken.None).ConfigureAwait(false);
				}
			},
			CancellationToken.None);

	// The bodies are kept nowhere, so a retry fetches the pages again.
	private Task RequeueAsync(Guid runId, List<DirectPage> batch, TimeSpan delay, Exception error)
	{
		var at = context.Time.GetUtcNow() + delay;
		var reason = FailurePolicy.Describe(error);
		return context.Store.RunAsync(
			runId,
			async tx =>
			{
				foreach (var page in batch)
					await tx.RequeueAsync(page.Request.Id, at, reason, CancellationToken.None).ConfigureAwait(false);
			},
			CancellationToken.None);
	}

	private Task FailAsync(Guid runId, DirectPage page, Exception error)
	{
		var reason = FailurePolicy.Describe(error);
		return context.Store.RunAsync(
			runId,
			async tx =>
			{
				await tx.FailAsync(page.Request.Id, reason, CancellationToken.None).ConfigureAwait(false);
				await tx.RecordFailureAsync(new NewFailure(FailureKind.Entry, FailureAction.Skip, step.Name, reason, RequestId: page.Request.Id), CancellationToken.None)
					.ConfigureAwait(false);
			},
			CancellationToken.None);
	}

	// Never throws: a lease not given back just expires.
	private async Task ReleaseAsync(Guid runId, List<DirectPage> pages)
	{
		foreach (var page in pages)
		{
			if (page.Request.LeasedUntil is not { } leasedUntil)
				continue;

			try
			{
				await context.Store.RunAsync(runId, tx => tx.ReleaseAsync(page.Request.Id, leasedUntil, CancellationToken.None), CancellationToken.None)
					.ConfigureAwait(false);
			}
			catch (Exception e) when (e is not OperationCanceledException)
			{
				// It comes back when the lease expires.
			}
		}
	}

	private sealed class Writer(ISink<TPage> sink, bool owned, AsyncServiceScope scope) : ICompletingConsumer, IAsyncDisposable
	{
		public ISink<TPage> Target => sink;

		public object Sink => sink;

		public ValueTask CompleteAsync(Guid runId, CancellationToken cancellationToken)
			=> sink.CompleteAsync(new SinkCompletion(runId), cancellationToken);

		public async ValueTask DisposeAsync()
		{
			if (owned)
				await sink.DisposeIfDisposableAsync().ConfigureAwait(false);

			await scope.DisposeAsync().ConfigureAwait(false);
		}
	}
}
