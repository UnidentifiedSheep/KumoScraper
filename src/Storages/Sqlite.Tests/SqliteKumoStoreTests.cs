using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Storage.Contracts.Tests;
using Microsoft.Extensions.DependencyInjection;

namespace Kumo.Storage.Sqlite.Tests;

public sealed class SqliteKumoStoreTests : KumoStoreContract
{
	private ServiceProvider? _services;

	protected override async ValueTask<IKumoStore> CreateStoreAsync(TimeProvider time, TypeRegistry types)
	{
		_services = await SqliteServices.CreateAsync(types, time);
		return _services.GetRequiredService<IKumoStore>();
	}

	public override async ValueTask DisposeAsync()
	{
		if (_services is not null)
			await _services.DisposeAsync();

		await base.DisposeAsync();
	}
}
