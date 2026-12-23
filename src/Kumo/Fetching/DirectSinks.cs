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

	public static async Task<DirectSinks> CreateAsync(IServiceProvider services, IEnumerable<StepDefinition> steps)
	{
		var sinks = new List<IDirectSink>();
		try
		{
			foreach (var step in steps.OfType<SinkStep>().Where(s => s.Direct))
			{
				var sink = (IDirectSink)Activator.CreateInstance(typeof(DirectSink<>).MakeGenericType(step.Source.Type), step)!;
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
