using Kumo.Abstractions.Storage;
using Kumo.Storage.EntityFramework.Entities;
using Microsoft.EntityFrameworkCore;

namespace Kumo.Storage.EntityFramework;

/// <summary>Bodies as brotli blobs in the same database.</summary>
public sealed class EfRawStore(IDbContextFactory<KumoDbContext> contexts, IKumoStorageDialect dialect) : IRawStore
{
	public async Task<string> PutAsync(Guid runId, ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
	{
		var entity = new RawBodyEntity(runId, body.Span);

		using (await dialect.AcquireAsync(cancellationToken).ConfigureAwait(false))
		{
			var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
			await using (context.ConfigureAwait(false))
			{
				context.RawBodies.Add(entity);
				await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
			}
		}

		return entity.Key;
	}

	public async Task<ReadOnlyMemory<byte>> GetAsync(string key, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(key);

		RawBodyEntity? entity;
		using (await dialect.AcquireAsync(cancellationToken).ConfigureAwait(false))
		{
			var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
			await using (context.ConfigureAwait(false))
				entity = await context.RawBodies.AsNoTracking().FirstOrDefaultAsync(b => b.Key == key, cancellationToken).ConfigureAwait(false);
		}

		return entity?.Decompress() ?? throw new KeyNotFoundException($"Raw body '{key}' does not exist.");
	}

	public async Task DeleteRunAsync(Guid runId, CancellationToken cancellationToken)
	{
		using (await dialect.AcquireAsync(cancellationToken).ConfigureAwait(false))
		{
			var context = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
			await using (context.ConfigureAwait(false))
			{
				await context.RawBodies.Where(b => b.RunId == runId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
				await dialect.AfterDeleteAsync(context, cancellationToken).ConfigureAwait(false);
			}
		}
	}
}
