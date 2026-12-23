using Kumo.Abstractions.Processing;
using Kumo.Sinks;
using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Pipelines;

/// <summary>The output of a step: items of <typeparamref name="T"/>.</summary>
public sealed class PipelineStage<T>
{
	private readonly PipelineBuilder _pipeline;
	private readonly string _step;

	internal PipelineStage(PipelineBuilder pipeline, string step)
	{
		_pipeline = pipeline;
		_step = step;
	}

	internal PipelineBuilder Pipeline => _pipeline;

	internal string Step => _step;

	public PipelineStage<TOutput> Process<TProcessor, TOutput>(Action<StepOptions>? configure = null)
		where TProcessor : class, IProcessor<T, TOutput>
	{
		var options = StepOptions.Of(configure);
		return Add<TOutput>(
			options.NameOr(typeof(TProcessor)),
			options,
			typeof(TProcessor),
			services => ActivatorUtilities.CreateInstance<TProcessor>(services));
	}

	public PipelineStage<TOutput> Select<TOutput>(string name, Func<T, TOutput> selector, Action<StepOptions>? configure = null)
		=> AddLambda<TOutput>(name, selector, configure, DelegateProcessors.Select(selector));

	public PipelineStage<TOutput> Select<TOutput>(
		string name,
		Func<T, CancellationToken, Task<TOutput>> selector,
		Action<StepOptions>? configure = null)
		=> AddLambda<TOutput>(name, selector, configure, DelegateProcessors.Select(selector));

	public PipelineStage<TOutput> SelectMany<TOutput>(
		string name,
		Func<T, IEnumerable<TOutput>> selector,
		Action<StepOptions>? configure = null)
		=> AddLambda<TOutput>(name, selector, configure, DelegateProcessors.SelectMany(selector));

	public PipelineStage<T> Where(string name, Func<T, bool> predicate, Action<StepOptions>? configure = null)
		=> AddLambda<T>(name, predicate, configure, DelegateProcessors.Where(predicate));

	public void SaveTo<TSink>(Action<StepOptions>? configure = null) where TSink : class, ISink<T>
	{
		var options = StepOptions.Of(configure);
		var name = options.NameOr(typeof(TSink));

		// Each worker would get its own instance, all of them writing the same file.
		if (options.Degree > 1 && typeof(FileSink<T>).IsAssignableFrom(typeof(TSink)))
			throw new ArgumentException($"File sink '{name}' cannot have workers of its own; give SaveTo one shared instance instead.");

		AddSink(name, options, services => ActivatorUtilities.CreateInstance<TSink>(services), ownsSink: true);
	}

	public void SaveTo(ISink<T> sink, Action<StepOptions>? configure = null)
	{
		ArgumentNullException.ThrowIfNull(sink);

		var options = StepOptions.Of(configure);
		AddSink(options.NameOr(sink.GetType()), options, _ => sink, ownsSink: false);
	}

	private PipelineStage<TOutput> AddLambda<TOutput>(string name, Delegate lambda, Action<StepOptions>? configure, object processor)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentNullException.ThrowIfNull(lambda);

		var options = StepOptions.Of(configure);
		options.EnsureNoName(name);
		return Add<TOutput>(name, options, lambda.Method.DeclaringType ?? typeof(T), _ => processor);
	}

	private PipelineStage<TOutput> Add<TOutput>(string name, StepOptions options, Type declarer, Func<IServiceProvider, object> create)
	{
		var source = StepSource.Output(_step, typeof(T));
		options.EnsureNotSink(name);
		_pipeline.Add(new ProcessStep(name, source, options.DepthFor(name, source, 0), options.StreamsIn(_pipeline), declarer, create, typeof(TOutput))
		{
			Parallelism = options.Degree,
		});
		return new PipelineStage<TOutput>(_pipeline, name);
	}

	private void AddSink(string name, StepOptions options, Func<IServiceProvider, object> create, bool ownsSink)
	{
		var source = StepSource.Output(_step, typeof(T));
		options.EnsureNotDirect(name);
		_pipeline.Add(new SinkStep(name, source, options.DepthFor(name, source, 0), options.StreamsIn(_pipeline), create, ownsSink)
		{
			Parallelism = options.Degree,
			BatchSize = options.BatchSize ?? SinkStep.DefaultBatchSize,
		});
	}
}
