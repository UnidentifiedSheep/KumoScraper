using System.Threading.Channels;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Processing;
using Kumo.Pipelines;
using Kumo.Running;
using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Fetching;

internal interface IDirectSink : IAsyncDisposable
{
	SinkStep Step { get; }

	IEnumerable<ICompletingConsumer> Writers { get; }

	Task AddWritersAsync(IServiceProvider services);

	Task WriteAsync(Page page, ItemOrigin origin, CancellationToken cancellationToken);
}

/// <summary>At most <see cref="StepDefinition.Parallelism"/> writes at once, each by a writer of its own.</summary>
internal sealed class DirectSink<TPage>(SinkStep step) : IDirectSink
	where TPage : Page
{
	private readonly List<Writer> _writers = [];
	private readonly Channel<Writer> _free = Channel.CreateUnbounded<Writer>();

	public SinkStep Step => step;

	public IEnumerable<ICompletingConsumer> Writers => _writers;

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

	public async Task WriteAsync(Page page, ItemOrigin origin, CancellationToken cancellationToken)
	{
		var writer = await _free.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			await writer.Target.WriteAsync([new SinkItem<TPage>((TPage)page, origin)], cancellationToken).ConfigureAwait(false);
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

	public async ValueTask DisposeAsync()
	{
		foreach (var writer in _writers)
			await writer.DisposeAsync().ConfigureAwait(false);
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
