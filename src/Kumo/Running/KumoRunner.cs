using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Pipelines;
using Kumo.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kumo.Running;

/// <summary>Runs every site's fetcher and every step's consumer until every stage is complete.</summary>
internal sealed class KumoRunner(
	IServiceProvider services,
	KumoPipelines pipelines,
	IKumoStore store,
	IRawStore raw,
	TypeRegistry types,
	KumoOptions options,
	TimeProvider time) : IKumoRunner
{
	public async Task<RunInfo> RunAsync(string pipeline, CancellationToken cancellationToken = default)
	{
		var definition = pipelines.Get(pipeline);
		var run = await store.CreateRunAsync(definition.Name, cancellationToken).ConfigureAwait(false);

		using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		var loops = new List<Task>();
		var consumers = new List<JournalConsumer>();
		var fetchers = new List<SiteFetcher>();

		// Everything after the run exists is inside the try: whatever fails, the run gets a final status.
		try
		{
			await EnqueueStartAsync(run.Id, definition, cancellationToken).ConfigureAwait(false);

			foreach (var step in definition.Steps)
				consumers.Add(ConsumerFactory.Create(services, step, Context()));

			foreach (var site in definition.Sites)
				fetchers.Add(SiteFetcherFactory.Create(services, definition.Name, site));

			var stages = new StageTracker(definition);
			loops.AddRange(fetchers.Select(f => f.RunAsync(run.Id, stop.Token)));
			loops.AddRange(consumers.Select(c => c.RunAsync(run.Id, stages.Completion(c.Definition.Source.Producer), stop.Token)));

			while (true)
			{
				if (loops.FirstOrDefault(l => l.IsFaulted) is { } failed)
					await failed.ConfigureAwait(false);

				await AdvanceAsync(run.Id, definition, consumers, stages, cancellationToken).ConfigureAwait(false);
				if (stages.AllComplete)
					break;

				await Task.Delay(options.PollInterval, time, cancellationToken).ConfigureAwait(false);
			}

			await StopAsync(stop, loops).ConfigureAwait(false);
			await store.SetRunStatusAsync(run.Id, RunStatus.Completed, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception e)
		{
			await StopAsync(stop, loops).ConfigureAwait(false);
			var status = e is OperationCanceledException && cancellationToken.IsCancellationRequested ? RunStatus.Cancelled : RunStatus.Failed;
			await store.SetRunStatusAsync(run.Id, status, CancellationToken.None).ConfigureAwait(false);
			throw;
		}
		finally
		{
			await consumers.Concat<object>(fetchers).DisposeAllAsync().ConfigureAwait(false);
		}

		return (await store.GetRunAsync(run.Id, cancellationToken).ConfigureAwait(false))!;
	}

	private ConsumerContext Context()
		=> new(
			store,
			types,
			new PageLoader(store, raw, types),
			new PayloadSerializer(types),
			time,
			options.PollInterval,
			services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance);

	private async Task EnqueueStartAsync(Guid runId, PipelineDefinition definition, CancellationToken cancellationToken)
	{
		var transaction = await store.BeginAsync(runId, cancellationToken).ConfigureAwait(false);
		await using (transaction.ConfigureAwait(false))
		{
			foreach (var site in definition.Sites)
				await transaction.EnqueueAsync(site.Name, site.StartRequests.Select(r => new NewRequest(r)), cancellationToken)
					.ConfigureAwait(false);

			await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
		}
	}

	/// <summary>Marks what became complete, from sources to consumers, until a pass changes nothing.</summary>
	private async Task AdvanceAsync(
		Guid runId,
		PipelineDefinition definition,
		IReadOnlyList<JournalConsumer> consumers,
		StageTracker stages,
		CancellationToken cancellationToken)
	{
		bool changed;
		do
		{
			changed = false;

			foreach (var site in definition.Sites.Where(s => !stages.IsComplete(StageKey.OfSite(s.Name))))
			{
				if (consumers.Any(c => c.Definition is FeedStep feed && feed.Site == site.Name && !stages.IsComplete(StageKey.OfStep(c.Name))))
					continue;

				var navigators = consumers.Where(c => c.Definition is NavigateStep && c.Definition.Source.Site == site.Name).ToList();
				if (!await IsSiteQuietAsync(runId, site.Name, navigators, cancellationToken).ConfigureAwait(false))
					continue;

				stages.Complete(StageKey.OfSite(site.Name));
				foreach (var navigator in navigators)
					stages.Complete(StageKey.OfStep(navigator.Name));

				changed = true;
			}

			foreach (var consumer in consumers.Where(c => !stages.IsComplete(StageKey.OfStep(c.Name))))
			{
				// A complete source no longer grows, so one look at the offset is enough.
				if (!stages.IsComplete(consumer.Definition.Source.Producer)
					|| !(await consumer.ProgressAsync(runId, cancellationToken).ConfigureAwait(false)).CaughtUp)
					continue;

				stages.Complete(StageKey.OfStep(consumer.Name));
				changed = true;
			}
		}
		while (changed);
	}

	// Checked twice, so requests a navigator queued between the checks are not missed.
	private async Task<bool> IsSiteQuietAsync(
		Guid runId,
		string site,
		IReadOnlyList<JournalConsumer> navigators,
		CancellationToken cancellationToken)
	{
		var before = await ProgressAsync(runId, navigators, cancellationToken).ConfigureAwait(false);
		if (!before.All(p => p.CaughtUp)
			|| !(await store.CountAsync(runId, site, cancellationToken).ConfigureAwait(false)).IsIdle)
			return false;

		var after = await ProgressAsync(runId, navigators, cancellationToken).ConfigureAwait(false);
		return before.SequenceEqual(after);
	}

	private static async Task<List<ConsumerProgress>> ProgressAsync(
		Guid runId,
		IReadOnlyList<JournalConsumer> consumers,
		CancellationToken cancellationToken)
	{
		var progress = new List<ConsumerProgress>(consumers.Count);
		foreach (var consumer in consumers)
			progress.Add(await consumer.ProgressAsync(runId, cancellationToken).ConfigureAwait(false));

		return progress;
	}

	private static async Task StopAsync(CancellationTokenSource stop, IReadOnlyList<Task> loops)
	{
		await stop.CancelAsync().ConfigureAwait(false);
		try
		{
			await Task.WhenAll(loops).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
		}
	}
}
