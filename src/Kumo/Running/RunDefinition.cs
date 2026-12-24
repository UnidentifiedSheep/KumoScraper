using System.Text.Json;
using Kumo.Abstractions.Serialization;
using Kumo.Pipelines;

namespace Kumo.Running;

/// <summary>What a run's stored positions depend on: which journal each step reads, what it is and what it writes.</summary>
internal static class RunDefinition
{
	private const int Version = 1;

	public static string Of(PipelinePlan plan, TypeRegistry types)
		=> JsonSerializer.Serialize(Snapshot(plan, types), JsonSerializerOptions.Web);

	/// <summary>Empty when the run can go on: added steps catch up, removed ones are left behind.</summary>
	public static IReadOnlyList<string> Changes(string? stored, PipelinePlan plan, TypeRegistry types)
	{
		if (Parse(stored) is not { } before)
			return [];

		var now = Snapshot(plan, types).Steps.ToDictionary(s => s.Name, StringComparer.Ordinal);
		var changes = new List<string>();
		foreach (var old in before.Steps)
		{
			if (!now.TryGetValue(old.Name, out var step))
				continue;

			if (old.Role != step.Role)
				changes.Add($"step '{old.Name}' was a {old.Role}, now a {step.Role}");

			if (old.Source != step.Source)
				changes.Add($"step '{old.Name}' read {old.Source}, now {step.Source}");

			if (old.Output != step.Output)
				changes.Add($"step '{old.Name}' wrote {old.Output}, now {step.Output}");
		}

		return changes;
	}

	// A snapshot this version cannot read is no reason to refuse: the journals are probed anyway.
	private static Definition? Parse(string? stored)
	{
		if (stored is null)
			return null;

		try
		{
			return JsonSerializer.Deserialize<Definition>(stored, JsonSerializerOptions.Web) is { Version: Version } definition ? definition : null;
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private static Definition Snapshot(PipelinePlan plan, TypeRegistry types)
		=> new(
			Version,
			[.. plan.Sites.Select(s => s.Name)],
			[.. plan.Steps.Select(s => new Step(s.Name, s.Role.ToString(), s.Source.Stage(types), s is ProcessStep process ? types.NameOf(process.Output) : null))]);

	private sealed record Definition(int Version, IReadOnlyList<string> Sites, IReadOnlyList<Step> Steps);

	private sealed record Step(string Name, string Role, string Source, string? Output);
}
