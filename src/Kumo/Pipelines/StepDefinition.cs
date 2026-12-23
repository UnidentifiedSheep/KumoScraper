using Kumo.Abstractions.Failures;

namespace Kumo.Pipelines;

/// <summary>A consumer of one journal; <see cref="Name"/> is also where its offset is kept.</summary>
/// <param name="Streaming">Reads as entries arrive; otherwise waits until the source is complete.</param>
internal abstract record StepDefinition(string Name, StepSource Source, int ParentDepth, bool Streaming)
{
	/// <summary>Types the step reads or writes; they go to the type registry.</summary>
	public abstract IEnumerable<Type> Types { get; }

	/// <summary>Its assembly is scanned for page types.</summary>
	public virtual Type? ScanRoot => null;

	public abstract StageRole Role { get; }

	/// <summary>Navigators and StartFrom fill queues; they need the network, so reprocessing leaves them out.</summary>
	public virtual bool MakesRequests => false;

	public int Parallelism { get; init; } = 1;

	/// <summary>Fed by its site's fetcher instead of a journal: it has no consumer and completes with the site.</summary>
	public bool Direct { get; init; }
}

/// <summary>Always streaming: its site cannot complete without it.</summary>
internal sealed record NavigateStep(string Name, StepSource Source, int ParentDepth, Type Navigator)
	: StepDefinition(Name, Source, ParentDepth, Streaming: true)
{
	public override IEnumerable<Type> Types => [Source.Type];

	public override Type? ScanRoot => Navigator;

	public override StageRole Role => StageRole.Navigator;

	public override bool MakesRequests => true;
}

internal sealed record ProcessStep(
	string Name,
	StepSource Source,
	int ParentDepth,
	bool Streaming,
	Type Declarer,
	Func<IServiceProvider, object> CreateProcessor,
	Type Output) : StepDefinition(Name, Source, ParentDepth, Streaming)
{
	public override IEnumerable<Type> Types => [Source.Type, Output];

	public override Type? ScanRoot => Declarer;

	public override StageRole Role => StageRole.Processor;
}

/// <summary>Items in, requests out to <paramref name="Site"/>'s queue.</summary>
internal sealed record FeedStep(string Name, StepSource Source, bool Streaming, string Site, Type Declarer, Delegate Feed)
	: StepDefinition(Name, Source, 0, Streaming)
{
	public override IEnumerable<Type> Types => [Source.Type];

	public override Type? ScanRoot => Declarer;

	public override StageRole Role => StageRole.StartFrom;

	public override bool MakesRequests => true;
}

/// <param name="OwnsSink">The runner created the sink and disposes it; a sink given as an instance belongs to the caller.</param>
internal sealed record SinkStep(
	string Name,
	StepSource Source,
	int ParentDepth,
	bool Streaming,
	Func<IServiceProvider, object> CreateSink,
	bool OwnsSink) : StepDefinition(Name, Source, ParentDepth, Streaming)
{
	public override IEnumerable<Type> Types => [Source.Type];

	public override StageRole Role => StageRole.Sink;

	public int BatchSize { get; init; } = DefaultBatchSize;

	public const int DefaultBatchSize = 100;

	/// <summary>Pages carry their bodies, so fewer of them at a time.</summary>
	public const int DefaultPageBatchSize = 10;
}
