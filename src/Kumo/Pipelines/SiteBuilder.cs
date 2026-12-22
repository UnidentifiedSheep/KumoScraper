using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Fetching;
using Microsoft.Extensions.DependencyInjection;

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

	/// <summary>Requests of the navigator go to this site's queue. Navigators load no parents unless asked.</summary>
	public SiteBuilder Navigate<TNavigator>(Action<StepOptions>? configure = null) where TNavigator : class
	{
		var page = ProcessorTypes.PageInput(typeof(TNavigator), typeof(Request))
			?? throw new ArgumentException(
				$"Navigator '{typeof(TNavigator).Name}' must implement IProcessor<TPage, Request> for a page type.");

		var options = StepOptions.Of(configure);
		var source = StepSource.Pages(Options.Name, page);
		_pipeline.Add(new NavigateStep(options.NameOr(typeof(TNavigator)), source, options.DepthFor(source, 0), typeof(TNavigator)));
		return this;
	}

	public PipelineStage<TOutput> Process<TProcessor, TOutput>(Action<StepOptions>? configure = null) where TProcessor : class
	{
		var page = ProcessorTypes.PageInput(typeof(TProcessor), typeof(TOutput))
			?? throw new ArgumentException(
				$"Processor '{typeof(TProcessor).Name}' must implement IProcessor<TPage, {typeof(TOutput).Name}> for a page type.");

		var options = StepOptions.Of(configure);
		return Add<TOutput>(
			options.NameOr(typeof(TProcessor)),
			page,
			options,
			typeof(TProcessor),
			services => ActivatorUtilities.CreateInstance<TProcessor>(services));
	}

	public PipelineStage<TOutput> Select<TPage, TOutput>(string name, Func<TPage, TOutput> selector, Action<StepOptions>? configure = null)
		where TPage : Page
		=> AddLambda<TPage, TOutput>(name, selector, configure, DelegateProcessors.Select(selector));

	public PipelineStage<TOutput> Select<TPage, TOutput>(
		string name,
		Func<TPage, CancellationToken, Task<TOutput>> selector,
		Action<StepOptions>? configure = null)
		where TPage : Page
		=> AddLambda<TPage, TOutput>(name, selector, configure, DelegateProcessors.Select(selector));

	public PipelineStage<TOutput> SelectMany<TPage, TOutput>(
		string name,
		Func<TPage, IEnumerable<TOutput>> selector,
		Action<StepOptions>? configure = null)
		where TPage : Page
		=> AddLambda<TPage, TOutput>(name, selector, configure, DelegateProcessors.SelectMany(selector));

	private PipelineStage<TOutput> AddLambda<TPage, TOutput>(
		string name,
		Delegate selector,
		Action<StepOptions>? configure,
		object processor)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentNullException.ThrowIfNull(selector);

		var options = StepOptions.Of(configure);
		options.EnsureNoName(name);
		return Add<TOutput>(name, typeof(TPage), options, selector.Method.DeclaringType ?? typeof(TPage), _ => processor);
	}

	private PipelineStage<TOutput> Add<TOutput>(
		string name,
		Type page,
		StepOptions options,
		Type declarer,
		Func<IServiceProvider, object> create)
	{
		var source = StepSource.Pages(Options.Name, page);
		_pipeline.Add(new ProcessStep(name, source, options.DepthFor(source, 1), options.IsStreaming, declarer, create, typeof(TOutput)));
		return new PipelineStage<TOutput>(_pipeline, name);
	}
}
