using Kumo.Running;

namespace Kumo.Pipelines;

public sealed class KumoBuilder
{
	private readonly List<PipelineBuilder> _pipelines = [];
	private readonly List<Type> _types = [];
	private readonly List<RunOnStartOptions> _starts = [];
	private readonly Dictionary<string, string> _owners = new(StringComparer.Ordinal);
	private readonly Dictionary<Type, string> _definitions = [];
	private readonly List<(Type Definition, Action<RunOnStartOptions>? Configure)> _typedStarts = [];

	public KumoBuilder AddPipeline(string name, Action<PipelineBuilder> configure)
		=> Add(name, configure, "a lambda");

	public KumoBuilder AddPipeline<TDefinition>()
		where TDefinition : IPipelineDefinition, new()
		=> AddPipeline(new TDefinition());

	/// <summary>An instance, when the definition takes parameters.</summary>
	public KumoBuilder AddPipeline(IPipelineDefinition definition)
	{
		ArgumentNullException.ThrowIfNull(definition);

		var type = definition.GetType();
		if (_definitions.ContainsKey(type))
			throw new ArgumentException($"Pipeline definition '{type.Name}' is added twice.", nameof(definition));

		Add(definition.StableName, definition.Define, type.Name);
		_definitions[type] = definition.StableName;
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

		if (_starts.Exists(s => s.Pipeline == pipeline))
			throw new ArgumentException($"Pipeline '{pipeline}' is run on start twice.", nameof(pipeline));

		var start = new RunOnStartOptions(pipeline);
		configure?.Invoke(start);
		_starts.Add(start);
		return this;
	}

	public KumoBuilder RunOnStart<TDefinition>(Action<RunOnStartOptions>? configure = null)
		where TDefinition : IPipelineDefinition
	{
		_typedStarts.Add((typeof(TDefinition), configure));
		return this;
	}

	internal IReadOnlyList<Type> Types => _types;

	internal IReadOnlyDictionary<Type, string> Definitions => _definitions;

	internal IReadOnlyList<RunOnStartOptions> Starts => _starts;

	internal IReadOnlyList<PipelinePlan> Build()
	{
		foreach (var (definition, configure) in _typedStarts)
		{
			var name = _definitions.GetValueOrDefault(definition)
				?? throw new ArgumentException($"RunOnStart names definition '{definition.Name}' that is not added.");
			RunOnStart(name, configure);
		}

		_typedStarts.Clear();

		if (_starts.Find(s => !_pipelines.Exists(p => p.Name == s.Pipeline)) is { } unknown)
			throw new ArgumentException($"RunOnStart names pipeline '{unknown.Pipeline}' that is not added.");

		return [.. _pipelines.Select(p => p.Build())];
	}

	private KumoBuilder Add(string name, Action<PipelineBuilder> configure, string owner)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentNullException.ThrowIfNull(configure);

		if (_owners.TryGetValue(name, out var taken))
			throw new ArgumentException($"Pipeline name '{name}' of {owner} is already taken by {taken}; names must be unique.", nameof(name));

		var pipeline = new PipelineBuilder(name);
		configure(pipeline);
		_pipelines.Add(pipeline);
		_owners[name] = owner;
		return this;
	}
}
