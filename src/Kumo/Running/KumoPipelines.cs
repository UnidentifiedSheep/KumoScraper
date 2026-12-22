using System.Collections.Frozen;
using Kumo.Pipelines;

namespace Kumo.Running;

internal sealed class KumoPipelines(IEnumerable<PipelinePlan> pipelines, IReadOnlyDictionary<Type, string>? definitions = null)
{
	private readonly FrozenDictionary<string, PipelinePlan> _byName = pipelines.ToFrozenDictionary(p => p.Name, StringComparer.Ordinal);
	private readonly FrozenDictionary<Type, string> _byDefinition = (definitions ?? new Dictionary<Type, string>()).ToFrozenDictionary();

	public IEnumerable<PipelinePlan> All => _byName.Values;

	public PipelinePlan Get(string name)
		=> _byName.GetValueOrDefault(name)
			?? throw new ArgumentException($"No pipeline '{name}'; there are: {string.Join(", ", _byName.Keys)}.", nameof(name));

	public string NameOf<TDefinition>()
		where TDefinition : IPipelineDefinition
		=> _byDefinition.GetValueOrDefault(typeof(TDefinition))
			?? throw new ArgumentException(
				$"Pipeline definition '{typeof(TDefinition).Name}' is not added; there are: {string.Join(", ", _byDefinition.Keys.Select(t => t.Name))}.");
}
