using System.Text;
using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Storage.Contracts.Tests;
using Kumo.Storage.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Storage.Sqlite.Tests;

public sealed class SqliteRawStoreTests : RawStoreContract
{
	private ServiceProvider? _services;

	protected override async ValueTask<IRawStore> CreateStoreAsync()
	{
		_services = await SqliteServices.CreateAsync(TypeRegistry.Create([]));
		return _services.GetRequiredService<IRawStore>();
	}

	[Fact]
	public async Task Text_is_kept_compressed_and_an_image_or_noise_as_it_is()
	{
		var run = await CreateRunAsync();
		var text = await Store.PutAsync(run, Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("<div class='item'>OC90</div>", 200))), Token);
		var image = await Store.PutAsync(run, new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }.Concat(Encoding.UTF8.GetBytes(new string('a', 4000))).ToArray(), Token);
		var noise = await Store.PutAsync(run, RandomBytes(4000), Token);

		Assert.Equal((0, 1, 1), (await EncodingOf(text), await EncodingOf(image), await EncodingOf(noise)));
	}

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	private async Task<int> EncodingOf(string key)
	{
		await using var context = await _services!.GetRequiredService<IDbContextFactory<KumoDbContext>>().CreateDbContextAsync(Token);
		return await context.Database.SqlQuery<int>($"""SELECT "Encoding" AS "Value" FROM "RawBodies" WHERE "Key" = {key}""").SingleAsync(Token);
	}

	protected override async Task<Guid> CreateRunAsync()
		=> (await _services!.GetRequiredService<IKumoStore>().CreateRunAsync("raw", TestContext.Current.CancellationToken)).Id;

	public override async ValueTask DisposeAsync()
	{
		if (_services is not null)
			await _services.DisposeAsync();

		await base.DisposeAsync();
	}
}
