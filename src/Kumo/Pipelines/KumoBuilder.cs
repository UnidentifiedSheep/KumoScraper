using Kumo.Running;

namespace Kumo.Pipelines;

public sealed class KumoBuilder
{
	private readonly List<PipelineBuilder> _pipelines = [];
	private readonly List<Type> _types = [];
	private readonly List<RunOnStartOptions> _starts = [];

	public KumoBuilder AddPipeline(string name, Action<PipelineBuilder> configure)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentNullException.ThrowIfNull(configure);

		if (_pipelines.Exists(p => p.Name == name))
			throw new ArgumentException($"Pipeline '{name}' is added twice.", nameof(name));

		var pipeline = new PipelineBuilder(name);
		configure(pipeline);
		_pipelines.Add(pipeline);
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

	internal IReadOnlyList<Type> Types => _types;

	internal IReadOnlyList<RunOnStartOptions> Starts => _starts;

	internal IReadOnlyList<PipelineDefinition> Build()
	{
		if (_starts.Find(s => !_pipelines.Exists(p => p.Name == s.Pipeline)) is { } unknown)
			throw new ArgumentException($"RunOnStart names pipeline '{unknown.Pipeline}' that is not added.");

		return [.. _pipelines.Select(p => p.Build())];
	}
}
