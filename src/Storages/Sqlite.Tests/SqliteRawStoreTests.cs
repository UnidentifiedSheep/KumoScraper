using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Storage.Contracts.Tests;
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

	protected override async Task<Guid> CreateRunAsync()
		=> (await _services!.GetRequiredService<IKumoStore>().CreateRunAsync("raw", TestContext.Current.CancellationToken)).Id;

	public override async ValueTask DisposeAsync()
	{
		if (_services is not null)
			await _services.DisposeAsync();

		await base.DisposeAsync();
	}
}
