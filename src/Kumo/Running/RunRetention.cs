using Kumo.Abstractions.Storage;

namespace Kumo.Running;

internal sealed class RunRetention(KumoPipelines pipelines, IKumoStore store, RunClaims claims, TimeProvider time)
{
	/// <summary>Deletes the runs the pipeline's retention no longer keeps, never one going on in this process.</summary>
	public async Task<int> CleanupAsync(string pipeline, CancellationToken cancellationToken)
	{
		var plan = pipelines.Get(pipeline);
		var runs = await store.ListRunsAsync(plan.Name, cancellationToken).ConfigureAwait(false);
		var deleted = 0;
		foreach (var run in plan.Retention.ToDelete(runs, time.GetUtcNow()).Where(r => !claims.IsActive(r.Id)))
		{
			await store.DeleteRunAsync(run.Id, cancellationToken).ConfigureAwait(false);
			deleted++;
		}

		return deleted;
	}
}
