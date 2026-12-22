using Kumo.Running;

namespace Kumo.Pipelines;

public sealed class KumoBuilder
{
	private readonly List<PipelineBuilder> _pipelines = [];
	private readonly List<Type> _types = [];
	private readonly List<RunOnStartOptions> _starts = [];
	private readonly Dictionary<string, string> _owners = new(StringComparer.Ordinal);
	private readonly Dictionary<Type, List<string>> _definitions = [];
	private readonly List<(Type Definition, Action<RunOnStartOptions>? Configure)> _typedStarts = [];

	public KumoBuilder AddPipeline(string name, Action<PipelineBuilder> configure)
		=> Add(name, configure, "a lambda");

	public KumoBuilder AddPipeline<TDefinition>()
		where TDefinition : IPipelineDefinition, new()
		=> AddPipeline(new TDefinition());

	/// <summary>An instance, when the definition takes parameters; one class may define several pipelines under different names.</summary>
	public KumoBuilder AddPipeline(IPipelineDefinition definition)
	{
		ArgumentNullException.ThrowIfNull(definition);

		var type = definition.GetType();
		Add(definition.StableName, definition.Define, type.Name);
		if (!_definitions.TryGetValue(type, out var names))
			_definitions[type] = names = [];

		names.Add(definition.StableName);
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

	/// <summary>Leaves the builder as it is, so it can be built again.</summary>
	internal KumoSetup Build()
	{
		var starts = _starts.ToList();
		foreach (var (definition, configure) in _typedStarts)
		{
			var start = new RunOnStartOptions(KumoPipelines.SingleName(definition, _definitions.GetValueOrDefault(definition)));
			configure?.Invoke(start);
			starts.Add(start);
		}

		if (starts.GroupBy(s => s.Pipeline).FirstOrDefault(g => g.Count() > 1) is { } twice)
			throw new ArgumentException($"Pipeline '{twice.Key}' is run on start twice.");

		if (starts.Find(s => !_pipelines.Exists(p => p.Name == s.Pipeline)) is { } unknown)
			throw new ArgumentException($"RunOnStart names pipeline '{unknown.Pipeline}' that is not added.");

		return new KumoSetup(
			[.. _pipelines.Select(p => p.Build())],
			_definitions.ToDictionary(d => d.Key, d => (IReadOnlyList<string>)[.. d.Value]),
			[.. _types],
			new RunOnStarts(starts));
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
