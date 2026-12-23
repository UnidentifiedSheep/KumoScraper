using Kumo.Fetching;

namespace Kumo.Pipelines;

internal sealed record PipelinePlan(
	string Name,
	IReadOnlyList<SiteOptions> Sites,
	IReadOnlyList<StepDefinition> Steps,
	RetentionPolicy Retention)
{
	/// <summary>The step and every step that reads, directly or not, what it writes; none of them may make requests.</summary>
	public IReadOnlyList<StepDefinition> StepsFrom(string step)
	{
		var start = Steps.FirstOrDefault(s => s.Name == step)
			?? throw new ArgumentException(
				$"Pipeline '{Name}' has no step '{step}'; there are: {string.Join(", ", Steps.Select(s => s.Name))}.",
				nameof(step));
		if (start.Direct)
			throw new ArgumentException($"Step '{step}' takes pages straight from the fetcher; nothing of it is stored to reprocess.", nameof(step));

		if (start.MakesRequests)
			throw new ArgumentException($"Step '{step}' makes requests; reprocessing runs without the network.", nameof(step));

		var steps = new List<StepDefinition> { start };
		for (var i = 0; i < steps.Count; i++)
			steps.AddRange(Steps.Where(s => s.Source.Step == steps[i].Name && !steps.Contains(s)));

		return steps.Find(s => s.MakesRequests) is { } feed
			? throw new InvalidOperationException($"Reprocessing from '{step}' would reach StartFrom '{feed.Name}', which needs the network.")
			: steps;
	}
}
