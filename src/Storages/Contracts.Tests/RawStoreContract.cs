using System.Text;
using Kumo.Abstractions.Storage;

namespace Kumo.Storage.Contracts.Tests;

/// <summary>Behaviour every <see cref="IRawStore"/> must have. Inherit and provide the store.</summary>
public abstract class RawStoreContract : IAsyncLifetime
{
	protected IRawStore Store { get; private set; } = null!;

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	protected abstract ValueTask<IRawStore> CreateStoreAsync();

	public async ValueTask InitializeAsync() => Store = await CreateStoreAsync();

	/// <summary>Bodies belong to runs, so the store under test needs real ones.</summary>
	protected abstract Task<Guid> CreateRunAsync();

	public virtual ValueTask DisposeAsync()
	{
		GC.SuppressFinalize(this);
		return ValueTask.CompletedTask;
	}

	[Fact]
	public async Task Body_round_trips()
	{
		var body = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("<div class='item'>OC90</div>", 500)));

		var key = await Store.PutAsync(await CreateRunAsync(), body, Token);

		Assert.Equal(body, (await Store.GetAsync(key, Token)).ToArray());
	}

	[Fact]
	public async Task Empty_body_round_trips()
	{
		var key = await Store.PutAsync(await CreateRunAsync(), ReadOnlyMemory<byte>.Empty, Token);

		Assert.True((await Store.GetAsync(key, Token)).IsEmpty);
	}

	[Fact]
	public async Task Delete_run_removes_only_its_bodies()
	{
		var run = await CreateRunAsync();
		var key = await Store.PutAsync(run, "a"u8.ToArray(), Token);
		var otherKey = await Store.PutAsync(await CreateRunAsync(), "b"u8.ToArray(), Token);

		await Store.DeleteRunAsync(run, Token);

		await Assert.ThrowsAsync<KeyNotFoundException>(() => Store.GetAsync(key, Token));
		Assert.Equal("b"u8.ToArray(), (await Store.GetAsync(otherKey, Token)).ToArray());
	}

	[Fact]
	public async Task Unknown_key_throws()
		=> await Assert.ThrowsAsync<KeyNotFoundException>(() => Store.GetAsync("0123456789abcdef0123456789abcdef/missing", Token));
}
