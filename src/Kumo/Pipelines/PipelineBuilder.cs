using Kumo.Fetching;

namespace Kumo.Pipelines;

public sealed class PipelineBuilder
{
	private readonly List<SiteOptions> _sites = [];
	private readonly List<StepDefinition> _steps = [];
	private RetentionPolicy _retention = RetentionPolicy.KeepAll;

	internal PipelineBuilder(string name) => Name = name;

	public string Name { get; }

	internal bool StreamsByDefault { get; private set; }

	public SiteBuilder Site(string name, Action<SiteOptions>? configure = null)
	{
		if (_sites.Exists(s => s.Name == name))
			throw new ArgumentException($"Site '{name}' is added twice to pipeline '{Name}'.", nameof(name));

		var site = new SiteOptions(name);
		configure?.Invoke(site);
		site.Validate();
		_sites.Add(site);
		return new SiteBuilder(this, site);
	}

	/// <summary>A run stays while this or <see cref="KeepFor"/> keeps it; applied in the background and by <c>CleanupAsync</c>.</summary>
	public PipelineBuilder KeepLastRuns(int runs)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(runs, 1);
		_retention = _retention with { KeepLastRuns = runs };
		return this;
	}

	public PipelineBuilder KeepFor(TimeSpan age)
	{
		ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(age, TimeSpan.Zero);
		_retention = _retention with { KeepFor = age };
		return this;
	}

	/// <summary>Every step reads as entries arrive unless it says <c>Waiting()</c>.</summary>
	public PipelineBuilder Streaming()
	{
		StreamsByDefault = true;
		return this;
	}

	internal void Add(StepDefinition step) => _steps.Add(step);

	internal PipelinePlan Build()
	{
		var duplicates = _steps.GroupBy(s => s.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
		if (duplicates.Count > 0)
			throw new InvalidOperationException(
				$"Pipeline '{Name}' has steps with the same name: {string.Join(", ", duplicates)}; use Named.");

		foreach (var direct in _steps.Where(s => s.Direct))
		{
			if (_steps.Find(s => !s.Direct && s.Source == direct.Source) is { } reader)
				throw new InvalidOperationException(
					$"Step '{reader.Name}' reads {direct.Source.Type.Name} of site '{direct.Source.Site}', but those pages go to the direct sink '{direct.Name}' and their bodies are not stored.");

			// A request completes when its batch is committed, which another sink of the pages could not wait for.
			if (direct is SinkStep { BatchSize: > 1 } && _steps.Find(s => s.Direct && s != direct && s.Source == direct.Source) is { } other)
				throw new InvalidOperationException(
					$"Direct sink '{direct.Name}' writes {direct.Source.Type.Name} in batches, so it must be their only direct sink; '{other.Name}' is another.");
		}

		StageGraph.EnsureNoCycles(Name, _steps);
		return new PipelinePlan(Name, _sites, _steps, _retention);
	}
}
