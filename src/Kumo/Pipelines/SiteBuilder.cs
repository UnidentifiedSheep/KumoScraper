using Kumo.Abstractions.Http;
using Kumo.Fetching;

namespace Kumo.Pipelines;

public sealed class SiteBuilder
{
	private readonly PipelineBuilder _pipeline;

	internal SiteBuilder(PipelineBuilder pipeline, SiteOptions site)
	{
		_pipeline = pipeline;
		Options = site;
	}

	public SiteOptions Options { get; }

	/// <summary>Requests of the navigator go to this site's queue.</summary>
	public SiteBuilder Navigate<TNavigator>() where TNavigator : class
	{
		var page = ProcessorTypes.PageInput(typeof(TNavigator), typeof(Request))
			?? throw new ArgumentException(
				$"Navigator '{typeof(TNavigator).Name}' must implement IProcessor<TPage, Request> for a page type.");

		_pipeline.Add(new NavigateStep(StepNames.Of(typeof(TNavigator)), StepSource.Pages(Options.Name, page), typeof(TNavigator)));
		return this;
	}

	public PipelineStage<TOutput> Process<TProcessor, TOutput>() where TProcessor : class
	{
		var page = ProcessorTypes.PageInput(typeof(TProcessor), typeof(TOutput))
			?? throw new ArgumentException(
				$"Processor '{typeof(TProcessor).Name}' must implement IProcessor<TPage, {typeof(TOutput).Name}> for a page type.");

		var step = new ProcessStep(StepNames.Of(typeof(TProcessor)), StepSource.Pages(Options.Name, page), typeof(TProcessor), typeof(TOutput));
		_pipeline.Add(step);
		return new PipelineStage<TOutput>(_pipeline, step.Name);
	}
}
