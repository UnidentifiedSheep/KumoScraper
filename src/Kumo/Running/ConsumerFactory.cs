using Kumo.Abstractions.Http;
using Kumo.Pipelines;
using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Running;

internal static class ConsumerFactory
{
	public static JournalConsumer Create(IServiceProvider services, StepDefinition step, ConsumerContext context)
		=> step switch
		{
			NavigateStep navigate => Make(
				typeof(NavigatorConsumer<>).MakeGenericType(navigate.Source.Type),
				navigate,
				ActivatorUtilities.CreateInstance(services, navigate.Navigator),
				owned: true,
				context),
			ProcessStep process => Make(
				typeof(ProcessorConsumer<,>).MakeGenericType(process.Source.Type, process.Output),
				process,
				process.CreateProcessor(services),
				owned: true,
				context),
			SinkStep save => Make(
				typeof(SinkConsumer<>).MakeGenericType(save.Source.Type),
				save,
				save.CreateSink(services),
				save.OwnsSink,
				context),
			FeedStep feed => Make(
				typeof(FeederConsumer<>).MakeGenericType(feed.Source.Type),
				feed,
				feed.Feed,
				owned: false,
				context),
			_ => throw new ArgumentException($"Unknown step '{step.GetType().Name}'.", nameof(step)),
		};

	private static JournalConsumer Make(Type consumer, StepDefinition step, object worker, bool owned, ConsumerContext context)
	{
		var created = (JournalConsumer)Activator.CreateInstance(consumer, step, worker, context)!;
		if (owned)
			created.Own(worker);

		return created;
	}
}
