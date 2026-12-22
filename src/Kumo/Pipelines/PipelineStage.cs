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

	public PipelineStage<TOutput> Process<TProcessor, TOutput>() where TProcessor : class, IProcessor<T, TOutput>
	{
		var step = new ProcessStep(StepNames.Of(typeof(TProcessor)), StepSource.Output(_step, typeof(T)), typeof(TProcessor), typeof(TOutput));
		_pipeline.Add(step);
		return new PipelineStage<TOutput>(_pipeline, step.Name);
	}

	public void SaveTo<TSink>() where TSink : class, ISink<T>
		=> _pipeline.Add(new SinkStep(
			StepNames.Of(typeof(TSink)),
			StepSource.Output(_step, typeof(T)),
			services => ActivatorUtilities.CreateInstance<TSink>(services),
			OwnsSink: true));

	public void SaveTo(ISink<T> sink)
	{
		ArgumentNullException.ThrowIfNull(sink);
		_pipeline.Add(new SinkStep(StepNames.Of(sink.GetType()), StepSource.Output(_step, typeof(T)), _ => sink, OwnsSink: false));
	}
}
