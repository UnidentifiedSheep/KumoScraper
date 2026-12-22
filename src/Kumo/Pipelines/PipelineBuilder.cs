using Kumo.Fetching;

namespace Kumo.Pipelines;

public sealed class PipelineBuilder
{
	private readonly List<SiteOptions> _sites = [];
	private readonly List<StepDefinition> _steps = [];

	internal PipelineBuilder(string name) => Name = name;

	public string Name { get; }

	public SiteBuilder Site(string name, Action<SiteOptions>? configure = null)
	{
		if (_sites.Exists(s => s.Name == name))
			throw new ArgumentException($"Site '{name}' is added twice to pipeline '{Name}'.", nameof(name));

		var site = new SiteOptions(name);
		configure?.Invoke(site);
		_sites.Add(site);
		return new SiteBuilder(this, site);
	}

	internal void Add(StepDefinition step) => _steps.Add(step);

	internal PipelineDefinition Build()
	{
		var duplicates = _steps.GroupBy(s => s.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
		if (duplicates.Count > 0)
			throw new InvalidOperationException(
				$"Pipeline '{Name}' has steps with the same name: {string.Join(", ", duplicates)}; use Named.");

		StageGraph.EnsureNoCycles(Name, _steps);
		return new PipelineDefinition(Name, _sites, _steps);
	}
}
