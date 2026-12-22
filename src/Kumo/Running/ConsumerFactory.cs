using Kumo.Pipelines;
using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Running;

/// <summary>Each consumer gets its own DI scope, so scoped services (a DbContext) are never shared between workers.</summary>
internal static class ConsumerFactory
{
	public static async Task<JournalConsumer> CreateAsync(IServiceProvider services, StepDefinition step, ConsumerContext context)
	{
		var scope = services.CreateAsyncScope();
		object? worker = null;
		var owned = false;
		try
		{
			(var consumer, worker, owned) = Make(scope.ServiceProvider, step);
			var created = (JournalConsumer)Activator.CreateInstance(consumer, step, worker, context)!;
			created.Own(owned ? worker : null, scope);
			return created;
		}
		catch
		{
			if (owned)
				await worker.DisposeIfDisposableAsync().ConfigureAwait(false);

			await scope.DisposeAsync().ConfigureAwait(false);
			throw;
		}
	}

	private static (Type Consumer, object Worker, bool Owned) Make(IServiceProvider services, StepDefinition step)
		=> step switch
		{
			NavigateStep navigate => (
				typeof(NavigatorConsumer<>).MakeGenericType(navigate.Source.Type),
				ActivatorUtilities.CreateInstance(services, navigate.Navigator),
				true),
			ProcessStep process => (
				typeof(ProcessorConsumer<,>).MakeGenericType(process.Source.Type, process.Output),
				process.CreateProcessor(services),
				true),
			SinkStep save => (typeof(SinkConsumer<>).MakeGenericType(save.Source.Type), save.CreateSink(services), save.OwnsSink),
			FeedStep feed => (typeof(FeederConsumer<>).MakeGenericType(feed.Source.Type), feed.Feed, false),
			_ => throw new ArgumentException($"Unknown step '{step.GetType().Name}'.", nameof(step)),
		};
}
