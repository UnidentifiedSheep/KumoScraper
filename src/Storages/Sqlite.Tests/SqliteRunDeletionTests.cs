using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Storage.Sqlite.Tests;

public sealed class SqliteRunDeletionTests
{
	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Deleting_a_run_deletes_its_raw_bodies()
	{
		await using var services = await SqliteServices.CreateAsync(TypeRegistry.Create([]));
		var store = services.GetRequiredService<IKumoStore>();
		var raw = services.GetRequiredService<IRawStore>();
		var run = await store.CreateRunAsync("shop", Token);
		var other = await store.CreateRunAsync("shop", Token);
		var key = await raw.PutAsync(run.Id, "<html/>"u8.ToArray(), Token);
		var otherKey = await raw.PutAsync(other.Id, "<html/>"u8.ToArray(), Token);

		await store.DeleteRunAsync(run.Id, Token);

		await Assert.ThrowsAsync<KeyNotFoundException>(() => raw.GetAsync(key, Token));
		Assert.False((await raw.GetAsync(otherKey, Token)).IsEmpty);
	}
}
