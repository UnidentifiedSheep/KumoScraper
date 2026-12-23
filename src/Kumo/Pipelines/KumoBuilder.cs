using Kumo.Running;
using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Pipelines;

/// <summary>Records what is declared; pipelines are defined later, from the built provider, so definitions can take services.</summary>
public sealed class KumoBuilder
{
	private static readonly IServiceProvider NoServices = new ServiceCollection().BuildServiceProvider();

	private readonly List<Declared> _pipelines = [];
	private readonly List<Type> _types = [];
	private readonly List<(string Pipeline, Action<RunOnStartOptions>? Configure)> _starts = [];
	private readonly List<(Type Definition, Action<RunOnStartOptions>? Configure)> _typedStarts = [];

	internal bool RunsOnStart => _starts.Count > 0 || _typedStarts.Count > 0;

	public KumoBuilder AddPipeline(string name, Action<PipelineBuilder> configure)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentNullException.ThrowIfNull(configure);

		_pipelines.Add(new Declared(_ => new Lambda(name, configure), null));
		return this;
	}

	/// <summary>Created from DI when the pipelines are first needed, so its constructor can take services: configuration, options, singletons.</summary>
	public KumoBuilder AddPipeline<TDefinition>()
		where TDefinition : class, IPipelineDefinition
	{
		_pipelines.Add(new Declared(services => ActivatorUtilities.CreateInstance<TDefinition>(services), typeof(TDefinition)));
		return this;
	}

	/// <summary>An instance made by hand; one class may define several pipelines under different names.</summary>
	public KumoBuilder AddPipeline(IPipelineDefinition definition)
	{
		ArgumentNullException.ThrowIfNull(definition);

		_pipelines.Add(new Declared(_ => definition, definition.GetType()));
		return this;
	}

	/// <summary>For a type that shows up in no pipeline signature and no scanned assembly.</summary>
	public KumoBuilder RegisterType<T>()
	{
		_types.Add(typeof(T));
		return this;
	}

	/// <summary>Runs the pipeline in a hosted service when the application starts.</summary>
	public KumoBuilder RunOnStart(string pipeline, Action<RunOnStartOptions>? configure = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(pipeline);

		_starts.Add((pipeline, configure));
		return this;
	}

	public KumoBuilder RunOnStart<TDefinition>(Action<RunOnStartOptions>? configure = null)
		where TDefinition : IPipelineDefinition
	{
		_typedStarts.Add((typeof(TDefinition), configure));
		return this;
	}

	internal KumoSetup Build() => Build(NoServices);

	/// <summary>Defines and checks every pipeline; leaves the builder as it is, so it can be built again.</summary>
	internal KumoSetup Build(IServiceProvider services)
	{
		var plans = new List<PipelinePlan>();
		var owners = new Dictionary<string, string>(StringComparer.Ordinal);
		var definitions = new Dictionary<Type, List<string>>();

		foreach (var declared in _pipelines)
		{
			var definition = declared.Create(services);
			var owner = declared.Type?.Name ?? "a lambda";
			var name = definition.StableName;
			ArgumentException.ThrowIfNullOrWhiteSpace(name);

			if (owners.TryGetValue(name, out var taken))
				throw new ArgumentException($"Pipeline name '{name}' of {owner} is already taken by {taken}; names must be unique.");

			var pipeline = new PipelineBuilder(name);
			definition.Define(pipeline);
			plans.Add(pipeline.Build());
			owners[name] = owner;

			if (declared.Type is { } type)
				(definitions.TryGetValue(type, out var names) ? names : definitions[type] = []).Add(name);
		}

		var resolved = definitions.ToDictionary(d => d.Key, d => (IReadOnlyList<string>)d.Value);
		var starts = _starts.Select(s => Start(s.Pipeline, s.Configure))
			.Concat(_typedStarts.Select(s => Start(KumoPipelines.SingleName(s.Definition, resolved.GetValueOrDefault(s.Definition)), s.Configure)))
			.ToList();

		if (starts.GroupBy(s => s.Pipeline).FirstOrDefault(g => g.Count() > 1) is { } twice)
			throw new ArgumentException($"Pipeline '{twice.Key}' is run on start twice.");

		if (starts.Find(s => !owners.ContainsKey(s.Pipeline)) is { } unknown)
			throw new ArgumentException($"RunOnStart names pipeline '{unknown.Pipeline}' that is not added.");

		return new KumoSetup(plans, resolved, [.. _types], new RunOnStarts(starts));
	}

	private static RunOnStartOptions Start(string pipeline, Action<RunOnStartOptions>? configure)
	{
		var start = new RunOnStartOptions(pipeline);
		configure?.Invoke(start);
		return start;
	}

	/// <param name="Type">The definition class; null for a lambda.</param>
	private sealed record Declared(Func<IServiceProvider, IPipelineDefinition> Create, Type? Type);

	private sealed class Lambda(string name, Action<PipelineBuilder> configure) : IPipelineDefinition
	{
		public string StableName => name;

		public void Define(PipelineBuilder pipeline) => configure(pipeline);
	}
}
