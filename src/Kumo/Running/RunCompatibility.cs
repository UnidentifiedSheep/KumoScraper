using System.Text.Json;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Fetching;
using Kumo.Pipelines;
using Kumo.Serialization;

namespace Kumo.Running;

/// <summary>Whether a run can go on with the pipeline as it is defined now, told before anything of it starts.</summary>
internal sealed class RunCompatibility(IKumoStore store, TypeRegistry types)
{
	private readonly RequestSerializer _requests = new(types);
	private readonly PayloadSerializer _payloads = new(types);

	/// <summary>Why not; empty when it can.</summary>
	/// <param name="reset">Steps that start over and read their source from the beginning.</param>
	public async Task<IReadOnlyList<string>> CheckAsync(
		PipelinePlan plan,
		RunInfo run,
		RunMode mode,
		IReadOnlyCollection<string> reset,
		CancellationToken cancellationToken)
	{
		var problems = new List<string>(RunDefinition.Changes(run.Definition, plan, types));
		foreach (var step in plan.Steps.Where(s => !s.Direct && (!mode.Offline || !s.MakesRequests)))
		{
			if (await ProbeAsync(run.Id, step, reset.Contains(step.Name), cancellationToken).ConfigureAwait(false) is { } problem)
				problems.Add(problem);
		}

		if (!mode.Offline)
		{
			foreach (var site in plan.Sites)
			{
				if (await ProbeQueueAsync(run.Id, site.Name, cancellationToken).ConfigureAwait(false) is { } problem)
					problems.Add(problem);
			}
		}

		return problems;
	}

	// The first entry still to read and the last one: a change of types in between shows in one of them.
	private async Task<string?> ProbeAsync(Guid runId, StepDefinition step, bool fromStart, CancellationToken cancellationToken)
	{
		var stage = step.Source.Stage(types);
		var last = await store.LastSeqAsync(runId, stage, cancellationToken).ConfigureAwait(false);
		var offsets = fromStart ? null : await store.GetOffsetsAsync(runId, step.Name, cancellationToken).ConfigureAwait(false);
		var read = offsets is { Count: > 0 } ? offsets.Values.Min() : 0;
		if (read >= last)
			return null;

		foreach (var after in new[] { read, last - 1 }.Distinct())
		{
			foreach (var entry in await store.ReadAsync(runId, stage, after, 1, Partition.All, cancellationToken).ConfigureAwait(false))
			{
				try
				{
					Read(step, entry);
				}
				catch (Exception e) when (e is not OperationCanceledException)
				{
					return $"step '{step.Name}' cannot read entry {entry.Seq} of {stage}: {e.Message}";
				}
			}
		}

		return null;
	}

	private async Task<string?> ProbeQueueAsync(Guid runId, string site, CancellationToken cancellationToken)
	{
		try
		{
			await store.ListRequestsAsync(runId, site, RequestStatus.Pending, 1, cancellationToken).ConfigureAwait(false);
			return null;
		}
		catch (Exception e) when (e is JournalFormatException or JsonException or FormatException)
		{
			return $"queued requests of site '{site}' cannot be read: {e.Message}";
		}
	}

	private void Read(StepDefinition step, JournalEntry entry)
	{
		if (!step.Source.IsPages)
		{
			_payloads.FromEntry(entry);
			return;
		}

		types.Resolve(entry.Type);
		_requests.Deserialize(PageJournal.Read(entry).Request);
	}
}
