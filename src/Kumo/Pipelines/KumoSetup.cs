using Kumo.Running;

namespace Kumo.Pipelines;

/// <summary>What <see cref="KumoBuilder"/> declared, checked and resolved.</summary>
internal sealed record KumoSetup(
	IReadOnlyList<PipelinePlan> Pipelines,
	IReadOnlyDictionary<Type, IReadOnlyList<string>> Definitions,
	IReadOnlyList<Type> Types,
	RunOnStarts Starts);
