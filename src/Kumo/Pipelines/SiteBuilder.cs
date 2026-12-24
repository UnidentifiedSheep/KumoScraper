using Kumo.Abstractions.Http;
using Kumo.Abstractions.Pages;
using Kumo.Abstractions.Processing;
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
		var name = options.NameOr(typeof(TNavigator));
		options.EnsureNotSink(name);
		_pipeline.Add(new NavigateStep(name, source, options.DepthFor(name, source, 0), typeof(TNavigator))
		{
			Parallelism = options.Degree,
		});
		return this;
	}

	/// <summary>Items of <paramref name="source"/> become requests of this site; URLs must be absolute.</summary>
	public SiteBuilder StartFrom<T>(PipelineStage<T> source, Func<T, Request> request, Action<StepOptions>? configure = null)
	{
		ArgumentNullException.ThrowIfNull(request);

		return AddFeed(source, request, item => [request(item)], configure);
	}

	public SiteBuilder StartFrom<T>(
		PipelineStage<T> source,
		Func<T, IEnumerable<Request>> requests,
		Action<StepOptions>? configure = null)
	{
		ArgumentNullException.ThrowIfNull(requests);

		return AddFeed(source, requests, requests, configure);
	}

	/// <summary>Pages of this site into a sink, bodies and all, with nothing copied into a journal; with <c>Direct()</c> their bodies are not stored at all.</summary>
	public SiteBuilder SaveTo<TPage>(ISink<TPage> sink, Action<StepOptions>? configure = null)
		where TPage : Page
	{
		ArgumentNullException.ThrowIfNull(sink);

		var options = StepOptions.Of(configure);
		return AddPageSink<TPage>(options.NameOr(sink.GetType()), options, _ => sink, ownsSink: false);
	}

	public SiteBuilder SaveTo<TPage, TSink>(Action<StepOptions>? configure = null)
		where TPage : Page
		where TSink : class, ISink<TPage>
	{
		var options = StepOptions.Of(configure);
		return AddPageSink<TPage>(options.NameOr(typeof(TSink)), options, services => ActivatorUtilities.CreateInstance<TSink>(services), ownsSink: true);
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

	private SiteBuilder AddPageSink<TPage>(string name, StepOptions options, Func<IServiceProvider, object> create, bool ownsSink)
	{
		var source = StepSource.Pages(Options.Name, typeof(TPage));
		if (options.IsDirect)
			options.EnsureFitsDirect(name);

		_pipeline.Add(new SinkStep(name, source, options.DepthFor(name, source, 0), options.IsDirect || options.StreamsIn(_pipeline), create, ownsSink)
		{
			Parallelism = options.Degree,
			BatchSize = options.BatchSize ?? (options.IsDirect ? 1 : SinkStep.DefaultPageBatchSize),
			Direct = options.IsDirect,
		});
		return this;
	}

	private SiteBuilder AddFeed<T>(
		PipelineStage<T> source,
		Delegate lambda,
		Func<T, IEnumerable<Request>> feed,
		Action<StepOptions>? configure)
	{
		ArgumentNullException.ThrowIfNull(source);
		if (source.Pipeline != _pipeline)
			throw new ArgumentException($"StartFrom of site '{Options.Name}' takes a step of another pipeline.", nameof(source));

		var options = StepOptions.Of(configure);
		var from = StepSource.Output(source.Step, typeof(T));
		var name = options.Name ?? $"{Options.Name}<-{source.Step}";
		options.DepthFor(name, from, 0);
		options.EnsureNotSink(name);
		_pipeline.Add(new FeedStep(
			name,
			from,
			options.StreamsIn(_pipeline),
			Options.Name,
			lambda.Method.DeclaringType ?? typeof(T),
			feed)
		{
			Parallelism = options.Degree,
		});
		return this;
	}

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
		options.EnsureNotSink(name);
		_pipeline.Add(new ProcessStep(name, source, options.DepthFor(name, source, 1), options.StreamsIn(_pipeline), declarer, create, typeof(TOutput))
		{
			Parallelism = options.Degree,
		});
		return new PipelineStage<TOutput>(_pipeline, name);
	}
}
