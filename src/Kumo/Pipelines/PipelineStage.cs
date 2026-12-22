using Kumo.Abstractions.Processing;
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

	public PipelineStage<TOutput> Select<TOutput>(string name, Func<T, TOutput> selector)
		=> AddLambda<TOutput>(name, selector, DelegateProcessors.Select(selector));

	public PipelineStage<TOutput> Select<TOutput>(string name, Func<T, CancellationToken, Task<TOutput>> selector)
		=> AddLambda<TOutput>(name, selector, DelegateProcessors.Select(selector));

	public PipelineStage<TOutput> SelectMany<TOutput>(string name, Func<T, IEnumerable<TOutput>> selector)
		=> AddLambda<TOutput>(name, selector, DelegateProcessors.SelectMany(selector));

	public PipelineStage<T> Where(string name, Func<T, bool> predicate)
		=> AddLambda<T>(name, predicate, DelegateProcessors.Where(predicate));

	public void SaveTo<TSink>(Action<StepOptions>? configure = null) where TSink : class, ISink<T>
	{
		var options = StepOptions.Of(configure);
		AddSink(options.NameOr(typeof(TSink)), options, services => ActivatorUtilities.CreateInstance<TSink>(services), ownsSink: true);
	}

	public void SaveTo(ISink<T> sink, Action<StepOptions>? configure = null)
	{
		ArgumentNullException.ThrowIfNull(sink);

		var options = StepOptions.Of(configure);
		AddSink(options.NameOr(sink.GetType()), options, _ => sink, ownsSink: false);
	}

	private PipelineStage<TOutput> AddLambda<TOutput>(string name, Delegate lambda, object processor)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentNullException.ThrowIfNull(lambda);

		return Add<TOutput>(name, new StepOptions(), lambda.Method.DeclaringType ?? typeof(T), _ => processor);
	}

	private PipelineStage<TOutput> Add<TOutput>(string name, StepOptions options, Type declarer, Func<IServiceProvider, object> create)
	{
		var source = StepSource.Output(_step, typeof(T));
		_pipeline.Add(new ProcessStep(name, source, options.DepthFor(source, 0), declarer, create, typeof(TOutput)));
		return new PipelineStage<TOutput>(_pipeline, name);
	}

	private void AddSink(string name, StepOptions options, Func<IServiceProvider, object> create, bool ownsSink)
	{
		var source = StepSource.Output(_step, typeof(T));
		options.DepthFor(source, 0);
		_pipeline.Add(new SinkStep(name, source, create, ownsSink));
	}
}
