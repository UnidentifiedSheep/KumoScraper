namespace Kumo.Pipelines;

public sealed class StepOptions
{
	public const int MaxParallelism = 64;

	internal string? Name { get; private set; }

	internal int? ParentDepth { get; private set; }

	internal bool IsStreaming { get; private set; }

	internal int Degree { get; private set; } = 1;

	/// <summary>Wins over <c>[KumoStep]</c> and the type name.</summary>
	public StepOptions Named(string name)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		Name = name;
		return this;
	}

	/// <summary>Parents loaded with each page: 0 — none, 1 — the parent only, and so on.</summary>
	public StepOptions WithParents(int depth)
	{
		ArgumentOutOfRangeException.ThrowIfNegative(depth);
		ParentDepth = depth;
		return this;
	}

	/// <summary>Read entries as they arrive instead of waiting until the source is complete.</summary>
	public StepOptions Streaming()
	{
		IsStreaming = true;
		return this;
	}

	/// <summary>n workers, each on the entries with <c>seq % n</c> equal to its index; fixed for a run once it starts.</summary>
	public StepOptions Parallelism(int workers)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(workers, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(workers, MaxParallelism);
		Degree = workers;
		return this;
	}

	internal static StepOptions Of(Action<StepOptions>? configure)
	{
		var options = new StepOptions();
		configure?.Invoke(options);
		return options;
	}

	internal string NameOr(Type type) => Name ?? StepNames.Of(type);

	internal int DepthFor(string step, StepSource source, int pagesDefault)
	{
		if (source.IsPages)
			return ParentDepth ?? pagesDefault;

		return ParentDepth is null
			? 0
			: throw new ArgumentException($"WithParents applies to steps that read pages; '{step}' reads {source.Type.Name}.");
	}

	internal void EnsureNoName(string name)
	{
		if (Name is not null)
			throw new ArgumentException($"Step '{name}' already has a name; Named is for steps named after their type.");
	}
}
