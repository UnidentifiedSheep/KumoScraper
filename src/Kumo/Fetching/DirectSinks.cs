using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Processing;
using Kumo.Pipelines;
using Kumo.Running;

namespace Kumo.Fetching;

/// <summary>A site's direct sinks in one run: its fetcher writes accepted pages into them, no journal in between.</summary>
internal sealed class DirectSinks : IAsyncDisposable
{
	private readonly IReadOnlyList<IDirectSink> _sinks;

	private DirectSinks(IReadOnlyList<IDirectSink> sinks) => _sinks = sinks;

	public static DirectSinks None { get; } = new([]);

	public IEnumerable<ICompletingConsumer> Writers => _sinks.SelectMany(s => s.Writers);

	public static async Task<DirectSinks> CreateAsync(IServiceProvider services, IEnumerable<StepDefinition> steps, DirectContext context)
	{
		var sinks = new List<IDirectSink>();
		try
		{
			foreach (var step in steps.OfType<SinkStep>().Where(s => s.Direct))
			{
				var sink = (IDirectSink)Activator.CreateInstance(typeof(DirectSink<>).MakeGenericType(step.Source.Type), step, context)!;
				sinks.Add(sink);
				await sink.AddWritersAsync(services).ConfigureAwait(false);
			}
		}
		catch
		{
			await sinks.DisposeAllAsync().ConfigureAwait(false);
			throw;
		}

		return new DirectSinks(sinks);
	}

	public bool Takes(Type page) => _sinks.Any(s => s.Step.Source.Type == page);

	/// <summary>Pages of the type go to a buffer and are written and committed in batches; the build lets such a type have one direct sink only.</summary>
	public bool Batches(Type page) => _sinks.Any(s => s.Step.Source.Type == page && s.Batches);

	/// <summary>The page is the sink's from now on, and so is its request's lease.</summary>
	public ValueTask HandOverAsync(DirectPage page, CancellationToken cancellationToken)
		=> _sinks.Single(s => s.Step.Source.Type == page.Page.GetType()).HandOverAsync(page, cancellationToken);

	/// <summary>The batches' flushing, until cancelled.</summary>
	public Task RunAsync(Guid runId, CancellationToken cancellationToken) => Task.WhenAll(_sinks.Select(s => s.RunAsync(runId, cancellationToken)));

	/// <summary>The deepest that any sink of the page type asks for.</summary>
	public int ParentDepth(Type page) => _sinks.Where(s => s.Step.Source.Type == page).Max(s => s.Step.ParentDepth);

	/// <summary>Into each sink of the page's type in turn.</summary>
	/// <exception cref="DirectSinkException">A sink failed; the sinks before it already have the page.</exception>
	public async Task WriteAsync(Page page, ItemOrigin origin, CancellationToken cancellationToken)
	{
		foreach (var sink in _sinks.Where(s => s.Step.Source.Type == page.GetType()))
			await sink.WriteAsync(page, origin, cancellationToken).ConfigureAwait(false);
	}

	public ValueTask DisposeAsync() => _sinks.DisposeAllAsync();
}
