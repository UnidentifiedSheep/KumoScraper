using Kumo.Abstractions.Storage;
using Kumo.Pipelines;

namespace Kumo.Running;

/// <summary>Marks sites and steps of one run complete, from sources to consumers; a complete stage never reopens.</summary>
internal sealed class StageCompletion(
	IKumoStore store,
	PipelinePlan plan,
	Guid runId,
	IReadOnlyList<JournalConsumer> consumers,
	StageTracker stages)
{
	public bool AllComplete => stages.AllComplete;

	/// <summary>Until a pass changes nothing, so a chain of steps completes in one poll.</summary>
	public async Task AdvanceAsync(CancellationToken cancellationToken)
	{
		bool changed;
		do
		{
			changed = false;

			foreach (var site in plan.Sites.Where(s => !stages.IsComplete(StageKey.OfSite(s.Name))))
			{
				if (consumers.Any(c => c.Definition is FeedStep feed && feed.Site == site.Name && !stages.IsComplete(StageKey.OfStep(c.Name))))
					continue;

				var navigators = consumers.Where(c => c.Definition is NavigateStep && c.Definition.Source.Site == site.Name).ToList();
				if (!await IsSiteQuietAsync(site.Name, navigators, cancellationToken).ConfigureAwait(false))
					continue;

				// An idle queue has no page left in a direct sink: a request completes only after the write.
				stages.Complete(StageKey.OfSite(site.Name));
				foreach (var step in navigators.Select(n => n.Name).Concat(plan.Steps.Where(s => s.Direct && s.Source.Site == site.Name).Select(s => s.Name)))
					stages.Complete(StageKey.OfStep(step));

				changed = true;
			}

			foreach (var step in consumers.GroupBy(c => c.Name).Where(g => !stages.IsComplete(StageKey.OfStep(g.Key))))
			{
				// A complete source no longer grows, so one look at the offsets is enough.
				if (!stages.IsComplete(step.First().Definition.Source.Producer)
					|| !(await ProgressAsync([.. step], cancellationToken).ConfigureAwait(false)).All(p => p.CaughtUp))
					continue;

				stages.Complete(StageKey.OfStep(step.Key));
				changed = true;
			}
		}
		while (changed);
	}

	// Checked twice, so requests a navigator queued between the checks are not missed.
	private async Task<bool> IsSiteQuietAsync(string site, IReadOnlyList<JournalConsumer> navigators, CancellationToken cancellationToken)
	{
		var before = await ProgressAsync(navigators, cancellationToken).ConfigureAwait(false);
		if (!before.All(p => p.CaughtUp)
			|| !(await store.CountAsync(runId, site, cancellationToken).ConfigureAwait(false)).IsIdle)
			return false;

		var after = await ProgressAsync(navigators, cancellationToken).ConfigureAwait(false);
		return before.SequenceEqual(after);
	}

	// One read of the offsets and one of the journal's end per step, however many workers it has.
	private async Task<List<ConsumerProgress>> ProgressAsync(IReadOnlyList<JournalConsumer> workers, CancellationToken cancellationToken)
	{
		var progress = new List<ConsumerProgress>(workers.Count);
		foreach (var step in workers.GroupBy(w => w.Name))
		{
			var offsets = await store.GetOffsetsAsync(runId, step.Key, cancellationToken).ConfigureAwait(false);
			var lastSeq = await store.LastSeqAsync(runId, step.First().SourceStage, cancellationToken).ConfigureAwait(false);
			progress.AddRange(step.Select(w => new ConsumerProgress(offsets.GetValueOrDefault(w.Partition.Index), lastSeq, w.Partition)));
		}

		return progress;
	}
}
