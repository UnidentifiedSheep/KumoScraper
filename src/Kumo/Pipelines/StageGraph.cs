namespace Kumo.Pipelines;

/// <summary>A cycle of stages could never complete: each would wait for the next.</summary>
internal static class StageGraph
{
	public static void EnsureNoCycles(string pipeline, IReadOnlyList<StepDefinition> steps)
	{
		// Navigators feed their own site by design, so they stay out of the graph.
		var edges = steps
			.Where(s => s is not NavigateStep)
			.SelectMany(Edges)
			.ToLookup(e => e.From, e => e.To);

		var done = new HashSet<StageKey>();
		var path = new List<StageKey>();
		foreach (var start in edges.Select(g => g.Key).ToList())
			Visit(start);

		static IEnumerable<(StageKey From, StageKey To)> Edges(StepDefinition step)
		{
			yield return (step.Source.Producer, StageKey.OfStep(step.Name));
			if (step is FeedStep feed)
				yield return (StageKey.OfStep(step.Name), StageKey.OfSite(feed.Site));
		}

		void Visit(StageKey stage)
		{
			var index = path.IndexOf(stage);
			if (index >= 0)
				throw new InvalidOperationException(
					$"Pipeline '{pipeline}' has a cycle {string.Join(" -> ", path.Skip(index).Append(stage).Select(s => s.Name))}; use Navigate to feed a site from its own pages.");

			if (!done.Add(stage))
				return;

			path.Add(stage);
			foreach (var next in edges[stage])
				Visit(next);

			path.RemoveAt(path.Count - 1);
		}
	}
}
