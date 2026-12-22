using System.Collections.Concurrent;
using Kumo.Abstractions.Storage;
using Kumo.Fetching.Verdicts;

namespace Kumo.Running;

/// <summary>Runs going on in this process; a run is claimed before anything about it changes in storage.</summary>
internal sealed class RunClaims(IKumoStore store)
{
	private readonly ConcurrentDictionary<Guid, byte> _active = new();

	public bool IsActive(Guid runId) => _active.ContainsKey(runId);

	public void Claim(Guid runId)
	{
		if (!_active.TryAdd(runId, 0))
			throw new InvalidOperationException($"Run {runId} is already running in this process.");
	}

	/// <summary>Claims the run, then in one transaction moves it from <paramref name="expected"/> to Running with <paramref name="prepare"/>.</summary>
	public async Task ClaimAsync(RunInfo run, RunStatus expected, Func<IKumoTransaction, Task> prepare, CancellationToken cancellationToken)
	{
		Claim(run.Id);
		try
		{
			await store.RunAsync(
					run.Id,
					async tx =>
					{
						if (!await tx.ChangeRunStatusAsync(expected, RunStatus.Running, cancellationToken).ConfigureAwait(false))
							throw new InvalidOperationException($"Run {run.Id} is no longer {expected}; it changed meanwhile.");

						await prepare(tx).ConfigureAwait(false);
					},
					cancellationToken)
				.ConfigureAwait(false);
		}
		catch
		{
			Release(run.Id);
			throw;
		}
	}

	public void Release(Guid runId) => _active.TryRemove(runId, out _);
}
