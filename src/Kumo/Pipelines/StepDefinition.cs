namespace Kumo.Pipelines;

/// <summary>A consumer of one journal; <see cref="Name"/> is also where its offset is kept.</summary>
internal abstract record StepDefinition(string Name, StepSource Source, int ParentDepth)
{
	/// <summary>Types the step reads or writes; they go to the type registry.</summary>
	public abstract IEnumerable<Type> Types { get; }

	/// <summary>Its assembly is scanned for page types.</summary>
	public virtual Type? ScanRoot => null;
}

internal sealed record NavigateStep(string Name, StepSource Source, int ParentDepth, Type Navigator)
	: StepDefinition(Name, Source, ParentDepth)
{
	public override IEnumerable<Type> Types => [Source.Type];

	public override Type? ScanRoot => Navigator;
}

internal sealed record ProcessStep(
	string Name,
	StepSource Source,
	int ParentDepth,
	Type Declarer,
	Func<IServiceProvider, object> CreateProcessor,
	Type Output) : StepDefinition(Name, Source, ParentDepth)
{
	public override IEnumerable<Type> Types => [Source.Type, Output];

	public override Type? ScanRoot => Declarer;
}

/// <param name="OwnsSink">The runner created the sink and disposes it; a sink given as an instance belongs to the caller.</param>
internal sealed record SinkStep(string Name, StepSource Source, Func<IServiceProvider, object> CreateSink, bool OwnsSink)
	: StepDefinition(Name, Source, 0)
{
	public override IEnumerable<Type> Types => [Source.Type];
}
