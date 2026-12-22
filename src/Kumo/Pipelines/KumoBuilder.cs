namespace Kumo.Pipelines;

public sealed class KumoBuilder
{
	private readonly List<PipelineBuilder> _pipelines = [];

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

	internal IReadOnlyList<PipelineDefinition> Build() => [.. _pipelines.Select(p => p.Build())];
}
