using System.Collections.Frozen;
using Kumo.Pipelines;

namespace Kumo.Running;

internal sealed class KumoPipelines(IEnumerable<PipelineDefinition> pipelines)
{
	private readonly FrozenDictionary<string, PipelineDefinition> _byName = pipelines.ToFrozenDictionary(p => p.Name, StringComparer.Ordinal);

	public IEnumerable<PipelineDefinition> All => _byName.Values;

	public PipelineDefinition Get(string name)
		=> _byName.GetValueOrDefault(name)
			?? throw new ArgumentException($"No pipeline '{name}'; there are: {string.Join(", ", _byName.Keys)}.", nameof(name));
}
