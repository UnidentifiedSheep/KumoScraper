namespace Kumo.Pipelines;

/// <summary>A consumer of one journal; <see cref="Name"/> is also where its offset is kept.</summary>
internal abstract record StepDefinition(string Name, StepSource Source)
{
	/// <summary>Types the step reads or writes; they go to the type registry.</summary>
	public abstract IEnumerable<Type> Types { get; }
}

internal sealed record NavigateStep(string Name, StepSource Source, Type Navigator) : StepDefinition(Name, Source)
{
	public override IEnumerable<Type> Types => [Source.Type];
}

internal sealed record ProcessStep(string Name, StepSource Source, Type Processor, Type Output) : StepDefinition(Name, Source)
{
	public override IEnumerable<Type> Types => [Source.Type, Output];
}

/// <param name="OwnsSink">The runner created the sink and disposes it; a sink given as an instance belongs to the caller.</param>
internal sealed record SinkStep(string Name, StepSource Source, Func<IServiceProvider, object> CreateSink, bool OwnsSink)
	: StepDefinition(Name, Source)
{
	public override IEnumerable<Type> Types => [Source.Type];
}
