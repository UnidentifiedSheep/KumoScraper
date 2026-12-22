namespace Kumo.Pipelines;

public sealed class KumoBuilder
{
	private readonly List<PipelineBuilder> _pipelines = [];
	private readonly List<Type> _types = [];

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

	internal IReadOnlyList<Type> Types => _types;

	internal IReadOnlyList<PipelineDefinition> Build() => [.. _pipelines.Select(p => p.Build())];
}
