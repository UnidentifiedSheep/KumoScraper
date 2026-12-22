using Kumo.Abstractions.Storage;

namespace Kumo.Fetching.Verdicts;

internal static class Transactions
{
	public static async Task RunAsync(
		this IKumoStore store,
		Guid runId,
		Func<IKumoTransaction, Task> work,
		CancellationToken cancellationToken)
	{
		var tx = await store.BeginAsync(runId, cancellationToken).ConfigureAwait(false);
		await using (tx.ConfigureAwait(false))
		{
			await work(tx).ConfigureAwait(false);
			await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
		}
	}
}
