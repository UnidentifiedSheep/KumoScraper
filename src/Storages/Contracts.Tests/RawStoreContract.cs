using System.Text;
using Kumo.Abstractions.Storage;

namespace Kumo.Storage.Contracts.Tests;

/// <summary>Behaviour every <see cref="IRawStore"/> must have.</summary>
public abstract class RawStoreContract : IAsyncLifetime
{
	protected IRawStore Store { get; private set; } = null!;

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	protected abstract ValueTask<IRawStore> CreateStoreAsync();

	public async ValueTask InitializeAsync() => Store = await CreateStoreAsync();

	protected abstract Task<Guid> CreateRunAsync();

	protected static byte[] RandomBytes(int count)
	{
		var bytes = new byte[count];
		new Random(7).NextBytes(bytes);
		return bytes;
	}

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

	[Theory]
	[InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3 })]
	[InlineData(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0 })]
	public async Task Compressed_formats_round_trip(byte[] start)
	{
		var body = start.Concat(RandomBytes(4096)).ToArray();

		var key = await Store.PutAsync(await CreateRunAsync(), body, Token);

		Assert.Equal(body, (await Store.GetAsync(key, Token)).ToArray());
	}

	[Fact]
	public async Task A_body_that_does_not_compress_round_trips()
	{
		var body = RandomBytes(10_000);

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
