using System.Collections.Frozen;
using Kumo.Pipelines;

namespace Kumo.Running;

internal sealed class KumoPipelines(
	IEnumerable<PipelinePlan> pipelines,
	IReadOnlyDictionary<Type, IReadOnlyList<string>>? definitions = null)
{
	private readonly FrozenDictionary<string, PipelinePlan> _byName = pipelines.ToFrozenDictionary(p => p.Name, StringComparer.Ordinal);
	private readonly FrozenDictionary<Type, IReadOnlyList<string>> _byDefinition =
		(definitions ?? new Dictionary<Type, IReadOnlyList<string>>()).ToFrozenDictionary();

	public IEnumerable<PipelinePlan> All => _byName.Values;

	public PipelinePlan Get(string name)
		=> _byName.GetValueOrDefault(name)
			?? throw new ArgumentException($"No pipeline '{name}'; there are: {string.Join(", ", _byName.Keys)}.", nameof(name));

	public string NameOf<TDefinition>()
		where TDefinition : IPipelineDefinition
		=> SingleName(typeof(TDefinition), _byDefinition.GetValueOrDefault(typeof(TDefinition)));

	/// <summary>By type only while the class defines one pipeline; with several the name has to be given.</summary>
	public static string SingleName(Type definition, IReadOnlyList<string>? names)
		=> names switch
		{
			null or [] => throw new ArgumentException($"Pipeline definition '{definition.Name}' is not added."),
			[var name] => name,
			_ => throw new ArgumentException(
				$"Pipeline definition '{definition.Name}' defines several pipelines ({string.Join(", ", names)}); name the one you mean."),
		};
}
